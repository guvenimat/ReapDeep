using Dapper;
using Npgsql;

namespace ReapDeep.QueryApi.Auth;

public enum AccountDeletionOutcome
{
    Deleted,
    NotSignedIn,
    EmailMismatch,
    PasswordIncorrect,
    LastOwner,
    SoleMemberOrganizations,
}

public sealed record AccountDeletionResult(AccountDeletionOutcome Outcome, List<string> Organizations, long ApiKeysCreated, List<string> KeyHashes);

public sealed class AccountDeletionRepository(NpgsqlDataSource db)
{
    internal sealed record UserRecord(long Id, string Email, string? PasswordHash);
    internal sealed record MembershipRecord(long OrganizationId, string OrganizationName, string Role);
    internal sealed record CountRecord(long Members, long Owners);
    internal sealed record ProjectRecord(long Id, string Name);

    public async Task<AccountDeletionResult> DeleteAsync(long userId, string confirmEmail, Func<string?, bool> verifyPassword,
        bool deleteOrganizations, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var lockedOrganizations = new SortedSet<long>();
        while (true)
        {
            var memberOrganizations = (await conn.QueryAsync<long>(
                "SELECT organization_id FROM organization_members WHERE user_id = @UserId ORDER BY organization_id",
                new { UserId = userId }, tx)).AsList();
            var missing = memberOrganizations.Where(id => !lockedOrganizations.Contains(id)).ToArray();
            if (missing.Length == 0) break;
            foreach (var organizationId in missing)
            {
                await LockOrganizationAsync(conn, tx, organizationId, ct);
                lockedOrganizations.Add(organizationId);
            }
        }

        var user = await conn.QuerySingleOrDefaultAsync<UserRecord>(
            "SELECT id, email, password_hash FROM users WHERE id = @UserId FOR UPDATE", new { UserId = userId }, tx);
        if (user is null) return new(AccountDeletionOutcome.NotSignedIn, [], 0, []);
        if (!string.Equals(user.Email, confirmEmail, StringComparison.OrdinalIgnoreCase))
            return new(AccountDeletionOutcome.EmailMismatch, [], 0, []);
        if (!verifyPassword(user.PasswordHash)) return new(AccountDeletionOutcome.PasswordIncorrect, [], 0, []);

        var memberships = (await conn.QueryAsync<MembershipRecord>("""
            SELECT om.organization_id, o.name AS organization_name, om.role
            FROM organization_members om JOIN organizations o ON o.id = om.organization_id
            WHERE om.user_id = @UserId ORDER BY om.organization_id
            """, new { UserId = userId }, tx)).AsList();

        var lastOwner = new List<string>();
        var soleMember = new List<MembershipRecord>();
        foreach (var membership in memberships)
        {
            var count = await conn.QuerySingleAsync<CountRecord>("""
                SELECT count(*) AS members, count(*) FILTER (WHERE role = 'owner') AS owners
                FROM organization_members WHERE organization_id = @OrganizationId
                """, new { membership.OrganizationId }, tx);
            if (AccountDeletionRules.IsSoleMember(count.Members)) soleMember.Add(membership);
            else if (AccountDeletionRules.IsLastOwner(membership.Role, count.Members, count.Owners)) lastOwner.Add(membership.OrganizationName);
        }

        if (lastOwner.Count > 0) return new(AccountDeletionOutcome.LastOwner, lastOwner, 0, []);
        if (soleMember.Count > 0 && !deleteOrganizations)
            return new(AccountDeletionOutcome.SoleMemberOrganizations, [.. soleMember.Select(m => m.OrganizationName)], 0, []);

        var keyHashes = new List<string>();
        foreach (var membership in soleMember)
            keyHashes.AddRange(await DeleteOrganizationAsync(conn, tx, membership.OrganizationId, userId, ct));

        await ScrubEmailsAsync(conn, tx, user.Email, ct);
        await AnonymizeAuditAsync(conn, tx, user.Email, ct);

        var remainingKeys = await CountApiKeysAsync(conn, tx, userId, ct);
        await DeleteUserAsync(conn, tx, userId, ct);
        await tx.CommitAsync(ct);
        return new(AccountDeletionOutcome.Deleted, [], remainingKeys, keyHashes);
    }

    static async Task LockOrganizationAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long organizationId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock($1)", conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = organizationId });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    static async Task<List<string>> DeleteOrganizationAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long organizationId, long userId,
        CancellationToken ct)
    {
        var projects = (await conn.QueryAsync<ProjectRecord>(
            "SELECT id, name FROM projects WHERE organization_id = @OrganizationId ORDER BY id FOR UPDATE",
            new { OrganizationId = organizationId }, tx)).AsList();
        var keyHashes = projects.Count == 0
            ? []
            : (await conn.QueryAsync<string>("SELECT key_hash FROM api_keys WHERE project_id = ANY(@ProjectIds)",
                new { ProjectIds = projects.Select(p => p.Id).ToArray() }, tx)).AsList();

        foreach (var project in projects)
            await conn.ExecuteAsync("""
                INSERT INTO project_deletions (project_id, organization_id, name, requested_by)
                VALUES (@ProjectId, @OrganizationId, @Name, @UserId)
                """, new { ProjectId = project.Id, OrganizationId = organizationId, project.Name, UserId = userId }, tx);

        await conn.ExecuteAsync("DELETE FROM projects WHERE organization_id = @OrganizationId", new { OrganizationId = organizationId }, tx);
        await conn.ExecuteAsync("DELETE FROM organizations WHERE id = @OrganizationId", new { OrganizationId = organizationId }, tx);
        return keyHashes;
    }

    static async Task ScrubEmailsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string email, CancellationToken ct)
    {
        const string scrub = """
            UPDATE __TABLE__ SET __COLUMN__ = COALESCE((
                SELECT array_agg(e ORDER BY ord)
                FROM unnest(__COLUMN__) WITH ORDINALITY AS u(e, ord)
                WHERE lower(e) <> lower($1)
            ), '{}'::text[])
            WHERE __COLUMN__ IS NOT NULL AND EXISTS (SELECT 1 FROM unnest(__COLUMN__) AS e WHERE lower(e) = lower($1))
            """;
        await using (var delete = new NpgsqlCommand("""
            DELETE FROM alerts
            WHERE channel = 'email' AND email_to IS NOT NULL
              AND EXISTS (SELECT 1 FROM unnest(email_to) AS e WHERE lower(e) = lower($1))
              AND NOT EXISTS (SELECT 1 FROM unnest(email_to) AS e WHERE lower(e) <> lower($1))
            """, conn, tx))
        {
            delete.Parameters.Add(new NpgsqlParameter<string> { TypedValue = email });
            await delete.ExecuteNonQueryAsync(ct);
        }

        foreach (var (table, column) in new[] { ("alerts", "email_to"), ("ai_digest_schedules", "email_to"), ("ai_notes", "emailed_to") })
        {
            var sql = scrub.Replace("__TABLE__", table, StringComparison.Ordinal).Replace("__COLUMN__", column, StringComparison.Ordinal);
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = email });
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    static async Task AnonymizeAuditAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string email, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "UPDATE platform_audit SET actor_email = 'deleted-user' WHERE lower(actor_email) = lower($1)", conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = email });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    static async Task<long> CountApiKeysAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long userId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM api_keys WHERE created_by = $1", conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = userId });
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
    }

    static async Task DeleteUserAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long userId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("DELETE FROM users WHERE id = $1", conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = userId });
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
