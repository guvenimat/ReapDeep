using Dapper;
using Npgsql;
using ReapDeep.QueryApi.Auth;

namespace ReapDeep.QueryApi.Sso;

public enum SsoProvisionOutcome
{
    Linked,
    InvitationAccepted,
    Created,
    NotAMember,
    SsoDisabled,
}

public readonly record struct SsoProvisionResult(SsoProvisionOutcome Outcome, long UserId);

public sealed class SsoRepository(NpgsqlDataSource db)
{
    public sealed record SsoConfigRecord(string Protocol, bool Enabled, string? Issuer, string? ClientId, string? ClientSecretEncrypted, string DefaultRole);
    public sealed record SsoDomainRecord(string Domain);
    public sealed record SsoOrganizationRecord(long OrganizationId, string? Issuer, string? ClientId, string? ClientSecretEncrypted, string DefaultRole);
    public sealed record IdentityRecord(long UserId);
    public sealed record MembershipRecord(string Role);
    public sealed record UserRecord(long Id, string? PasswordHash);
    public sealed record EnforcementRecord(string Role, bool Enforced);

    public async Task<SsoConfigRecord?> GetOidcAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<SsoConfigRecord>("""
            SELECT s.protocol, s.enabled, s.issuer, s.client_id, s.client_secret_encrypted, s.default_role
            FROM organization_sso s
            WHERE s.organization_id = (SELECT organization_id FROM projects WHERE id = @ProjectId) AND s.protocol = 'oidc'
            """, new { ProjectId = projectId });
    }

    public async Task<SsoConfigRecord?> GetOidcByOrganizationAsync(long organizationId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<SsoConfigRecord>("""
            SELECT s.protocol, s.enabled, s.issuer, s.client_id, s.client_secret_encrypted, s.default_role
            FROM organization_sso s WHERE s.organization_id = @OrganizationId AND s.protocol = 'oidc'
            """, new { OrganizationId = organizationId });
    }

    public async Task<List<string>> ListDomainsAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<SsoDomainRecord>("""
            SELECT domain FROM organization_sso_domains
            WHERE organization_id = (SELECT organization_id FROM projects WHERE id = @ProjectId)
            ORDER BY domain
            """, new { ProjectId = projectId });
        return [.. rows.Select(row => row.Domain)];
    }

    public async Task<bool> IsEnforcedAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<bool>("""
            SELECT o.sso_enforced FROM organizations o
            WHERE o.id = (SELECT organization_id FROM projects WHERE id = @ProjectId)
            """, new { ProjectId = projectId });
    }

    public async Task UpsertOidcAsync(long projectId, string issuer, string clientId, string secretEncrypted, string defaultRole, bool enabled,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var organizationId = await conn.ExecuteScalarAsync<long>("SELECT organization_id FROM projects WHERE id = @ProjectId",
            new { ProjectId = projectId }, tx);
        await LockOrganizationAsync(conn, tx, organizationId, ct);
        await conn.ExecuteAsync("""
            INSERT INTO organization_sso (organization_id, protocol, enabled, issuer, client_id, client_secret_encrypted, default_role)
            VALUES (@OrganizationId, 'oidc', @Enabled, @Issuer, @ClientId, @Secret, @DefaultRole)
            ON CONFLICT (organization_id, protocol) DO UPDATE SET
                enabled = EXCLUDED.enabled,
                issuer = EXCLUDED.issuer,
                client_id = EXCLUDED.client_id,
                client_secret_encrypted = EXCLUDED.client_secret_encrypted,
                default_role = EXCLUDED.default_role,
                updated_at = now()
            """, new { OrganizationId = organizationId, Enabled = enabled, Issuer = issuer, ClientId = clientId, Secret = secretEncrypted, DefaultRole = defaultRole },
            tx);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteOidcAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var organizationId = await conn.ExecuteScalarAsync<long>("SELECT organization_id FROM projects WHERE id = @ProjectId",
            new { ProjectId = projectId }, tx);
        await LockOrganizationAsync(conn, tx, organizationId, ct);
        await conn.ExecuteAsync("DELETE FROM organization_sso WHERE organization_id = @OrganizationId AND protocol = 'oidc'",
            new { OrganizationId = organizationId }, tx);
        await tx.CommitAsync(ct);
    }

    public async Task<string?> ReplaceDomainsAsync(long projectId, IReadOnlyList<string> domains, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var organizationId = await conn.ExecuteScalarAsync<long>("SELECT organization_id FROM projects WHERE id = @ProjectId",
            new { ProjectId = projectId }, tx);
        await using (var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('organization_sso_domains', 0))", conn, tx))
            await command.ExecuteNonQueryAsync(ct);

        await conn.ExecuteAsync("DELETE FROM organization_sso_domains WHERE organization_id = @OrganizationId",
            new { OrganizationId = organizationId }, tx);
        foreach (var domain in domains)
        {
            var owner = await conn.ExecuteScalarAsync<long?>("SELECT organization_id FROM organization_sso_domains WHERE domain = @Domain",
                new { Domain = domain }, tx);
            if (owner is { } other && other != organizationId) return domain;
            try
            {
                await conn.ExecuteAsync("INSERT INTO organization_sso_domains (domain, organization_id) VALUES (@Domain, @OrganizationId)",
                    new { Domain = domain, OrganizationId = organizationId }, tx);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return domain;
            }
        }
        await tx.CommitAsync(ct);
        return null;
    }

    public async Task<bool> HasEnabledConfigWithDomainAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<bool>("""
            SELECT EXISTS (
                SELECT 1 FROM organization_sso s
                WHERE s.organization_id = (SELECT organization_id FROM projects WHERE id = @ProjectId)
                  AND s.protocol = 'oidc' AND s.enabled
                  AND EXISTS (SELECT 1 FROM organization_sso_domains d WHERE d.organization_id = s.organization_id))
            """, new { ProjectId = projectId });
    }

    public async Task<List<long>> SetEnforcementAsync(long projectId, bool enforced, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var organizationId = await conn.ExecuteScalarAsync<long>("SELECT organization_id FROM projects WHERE id = @ProjectId",
            new { ProjectId = projectId }, tx);
        await LockOrganizationAsync(conn, tx, organizationId, ct);
        await conn.ExecuteAsync("UPDATE organizations SET sso_enforced = @Enforced WHERE id = @OrganizationId",
            new { Enforced = enforced, OrganizationId = organizationId }, tx);
        if (!enforced)
        {
            await tx.CommitAsync(ct);
            return [];
        }
        var userIds = await conn.QueryAsync<long>("""
            DELETE FROM sessions
            WHERE auth_method = 'password'
              AND user_id IN (SELECT user_id FROM organization_members WHERE organization_id = @OrganizationId AND role <> 'owner')
            RETURNING user_id
            """, new { OrganizationId = organizationId }, tx);
        await tx.CommitAsync(ct);
        return [.. userIds.Distinct()];
    }

    public async Task<SsoOrganizationRecord?> FindOrganizationByDomainAsync(string domain, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<SsoOrganizationRecord>("""
            SELECT d.organization_id, s.issuer, s.client_id, s.client_secret_encrypted, s.default_role
            FROM organization_sso_domains d
            JOIN organization_sso s ON s.organization_id = d.organization_id AND s.protocol = 'oidc'
            WHERE d.domain = @Domain AND s.enabled
            """, new { Domain = domain });
    }

    public async Task<bool> IsDomainAllowedAsync(long organizationId, string domain, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM organization_sso_domains WHERE organization_id = @OrganizationId AND domain = @Domain)",
            new { OrganizationId = organizationId, Domain = domain });
    }

    public async Task<bool> IsPasswordSignInBlockedAsync(long userId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<EnforcementRecord>("""
            SELECT m.role, o.sso_enforced AS enforced
            FROM organization_members m JOIN organizations o ON o.id = m.organization_id
            WHERE m.user_id = @UserId
            """, new { UserId = userId });
        return SsoRules.PasswordSignInBlocked(rows.Select(row => (row.Role, row.Enforced)));
    }

    public async Task<SsoProvisionResult> ProvisionAsync(long organizationId, string protocol, string issuer, string subject, string email, string name,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockOrganizationAsync(conn, tx, organizationId, ct);
        var config = await conn.QuerySingleOrDefaultAsync<SsoConfigRecord>("""
            SELECT protocol, enabled, issuer, client_id, client_secret_encrypted, default_role
            FROM organization_sso WHERE organization_id = @OrganizationId AND protocol = @Protocol FOR SHARE
            """, new { OrganizationId = organizationId, Protocol = protocol }, tx);
        if (config is not { Enabled: true }) return new(SsoProvisionOutcome.SsoDisabled, 0);

        if (await conn.QuerySingleOrDefaultAsync<IdentityRecord>("""
                SELECT user_id FROM user_identities
                WHERE organization_id = @OrganizationId AND protocol = @Protocol AND issuer = @Issuer AND subject = @Subject
                """, new { OrganizationId = organizationId, Protocol = protocol, Issuer = issuer, Subject = subject }, tx) is { } identity)
        {
            var member = await conn.QuerySingleOrDefaultAsync<MembershipRecord>(
                "SELECT role FROM organization_members WHERE organization_id = @OrganizationId AND user_id = @UserId FOR UPDATE",
                new { OrganizationId = organizationId, UserId = identity.UserId }, tx);
            if (member is null) return new(SsoProvisionOutcome.NotAMember, identity.UserId);
            await conn.ExecuteAsync("""
                UPDATE user_identities SET last_login_at = now()
                WHERE organization_id = @OrganizationId AND protocol = @Protocol AND issuer = @Issuer AND subject = @Subject
                """, new { OrganizationId = organizationId, Protocol = protocol, Issuer = issuer, Subject = subject }, tx);
            await tx.CommitAsync(ct);
            return new(SsoProvisionOutcome.Linked, identity.UserId);
        }

        var user = await conn.QuerySingleOrDefaultAsync<UserRecord>("SELECT id, password_hash FROM users WHERE email = @Email FOR UPDATE",
            new { Email = email }, tx);
        long userId;
        SsoProvisionOutcome outcome;
        if (user is null)
        {
            userId = await conn.ExecuteScalarAsync<long>(
                "INSERT INTO users (email, name, password_hash, sso_only) VALUES (@Email, @Name, NULL, true) RETURNING id",
                new { Email = email, Name = name }, tx);
            if (await AddMembershipAsync(conn, tx, organizationId, userId, ct) == 0) return new(SsoProvisionOutcome.SsoDisabled, userId);
            outcome = SsoProvisionOutcome.Created;
        }
        else
        {
            userId = user.Id;
            var member = await conn.QuerySingleOrDefaultAsync<MembershipRecord>(
                "SELECT role FROM organization_members WHERE organization_id = @OrganizationId AND user_id = @UserId FOR UPDATE",
                new { OrganizationId = organizationId, UserId = userId }, tx);
            if (member is null) return new(SsoProvisionOutcome.NotAMember, userId);
            if (user.PasswordHash is null)
            {
                await conn.ExecuteAsync("UPDATE users SET sso_only = true WHERE id = @UserId", new { UserId = userId }, tx);
                outcome = SsoProvisionOutcome.InvitationAccepted;
            }
            else
            {
                outcome = SsoProvisionOutcome.Linked;
            }
        }

        await conn.ExecuteAsync("""
            INSERT INTO user_identities (user_id, organization_id, protocol, issuer, subject, last_login_at)
            VALUES (@UserId, @OrganizationId, @Protocol, @Issuer, @Subject, now())
            """, new { UserId = userId, OrganizationId = organizationId, Protocol = protocol, Issuer = issuer, Subject = subject }, tx);
        await tx.CommitAsync(ct);
        return new(outcome, userId);
    }

    static Task<int> AddMembershipAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long organizationId, long userId, CancellationToken ct) =>
        conn.ExecuteAsync("""
            INSERT INTO organization_members (organization_id, user_id, role, all_projects)
            SELECT @OrganizationId, @UserId, s.default_role, true
            FROM organization_sso s WHERE s.organization_id = @OrganizationId AND s.protocol = 'oidc'
            ON CONFLICT DO NOTHING
            """, new { OrganizationId = organizationId, UserId = userId }, tx);

    static async Task LockOrganizationAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long organizationId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock($1)", conn, tx);
        command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = organizationId });
        await command.ExecuteNonQueryAsync(ct);
    }
}
