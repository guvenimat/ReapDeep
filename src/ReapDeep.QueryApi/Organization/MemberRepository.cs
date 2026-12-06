using Dapper;
using Npgsql;
using ReapDeep.QueryApi.Auth;

namespace ReapDeep.QueryApi.Organization;

public enum AddMemberResult
{
    Added,
    AlreadyMember,
}

public sealed class MemberRepository(NpgsqlDataSource db)
{
    internal sealed record MembershipRecord(long OrganizationId, long UserId, string Role, bool AllProjects);
    internal sealed record MemberRecord(long UserId, string Email, string Name, string Role, DateTime CreatedAt, bool Pending, bool AllProjects);
    internal sealed record MemberProjectRecord(long UserId, long ProjectId);
    public readonly record struct MembershipChangeResult(MembershipError Error, bool UserDeleted);

    const string Select = """
        SELECT u.id AS user_id, u.email, u.name, m.role, m.created_at, u.password_hash IS NULL AND NOT u.sso_only AS pending, m.all_projects
        FROM organization_members m JOIN users u ON u.id = m.user_id
        WHERE m.organization_id = (SELECT organization_id FROM projects WHERE id = @ProjectId)
        """;

    public async Task<List<MemberRow>> ListAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = (await conn.QueryAsync<MemberRecord>(Select + " ORDER BY u.email", new { ProjectId = projectId })).AsList();
        var projects = (await conn.QueryAsync<MemberProjectRecord>("""
            SELECT user_id, project_id FROM member_projects
            WHERE organization_id = (SELECT organization_id FROM projects WHERE id = @ProjectId)
            """, new { ProjectId = projectId })).ToLookup(row => row.UserId);
        return [.. rows.Select(row => ToRow(row, projects[row.UserId]))];
    }

    public async Task<MemberRow?> GetAsync(long projectId, long userId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<MemberRecord>(Select + " AND u.id = @UserId", new { ProjectId = projectId, UserId = userId });
        if (row is null) return null;
        var projects = await conn.QueryAsync<MemberProjectRecord>("""
            SELECT user_id, project_id FROM member_projects
            WHERE organization_id = (SELECT organization_id FROM projects WHERE id = @ProjectId) AND user_id = @UserId
            """, new { ProjectId = projectId, UserId = userId });
        return ToRow(row, projects);
    }

    static MemberRow ToRow(MemberRecord row, IEnumerable<MemberProjectRecord> projects) =>
        new(row.UserId, row.Email, row.Name, row.Role, row.CreatedAt, row.Pending, row.AllProjects, [.. projects.Select(p => p.ProjectId)]);

    public async Task<(AddMemberResult Result, long UserId)> AddAsync(long projectId, string email, string name, string? passwordHash, string role,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var organizationId = await conn.ExecuteScalarAsync<long>("SELECT organization_id FROM projects WHERE id = @ProjectId",
            new { ProjectId = projectId }, tx);
        await LockOrganizationAsync(conn, tx, organizationId, ct);

        var userId = await conn.ExecuteScalarAsync<long?>("SELECT id FROM users WHERE email = @Email", new { Email = email }, tx);
        if (userId is null)
        {
            userId = await conn.ExecuteScalarAsync<long>(
                "INSERT INTO users (email, name, password_hash) VALUES (@Email, @Name, @Hash) RETURNING id",
                new { Email = email, Name = name, Hash = passwordHash }, tx);
        }

        var added = await conn.ExecuteAsync("""
            INSERT INTO organization_members (organization_id, user_id, role)
            SELECT organization_id, @UserId, @Role FROM projects WHERE id = @ProjectId
            ON CONFLICT DO NOTHING
            """, new { UserId = userId.Value, Role = role, ProjectId = projectId }, tx);
        if (added == 0) return (AddMemberResult.AlreadyMember, userId.Value);

        await tx.CommitAsync(ct);
        return (AddMemberResult.Added, userId.Value);
    }

    public async Task<MembershipChangeResult> ChangeAsync(long projectId, string actorRole, long userId, bool remove, string? newRole, bool? allProjects,
        IReadOnlyList<long>? projectIds, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var organizationId = await conn.ExecuteScalarAsync<long>("SELECT organization_id FROM projects WHERE id = @ProjectId",
            new { ProjectId = projectId }, tx);
        await LockOrganizationAsync(conn, tx, organizationId, ct);

        var members = (await conn.QueryAsync<MembershipRecord>("""
            SELECT organization_id, user_id, role, all_projects FROM organization_members
            WHERE organization_id = @OrganizationId
            FOR UPDATE
            """, new { OrganizationId = organizationId }, tx)).AsList();
        var current = members.FirstOrDefault(m => m.UserId == userId);
        var targetRole = remove ? null : newRole ?? current?.Role;
        var error = MembershipRules.CanChange(actorRole, members.ToDictionary(m => m.UserId, m => m.Role), userId, targetRole);
        if (error != MembershipError.None) return new(error, false);

        if (remove)
        {
            await conn.ExecuteAsync("DELETE FROM organization_members WHERE organization_id = @OrganizationId AND user_id = @UserId",
                new { OrganizationId = organizationId, UserId = userId }, tx);
            await conn.ExecuteAsync("DELETE FROM user_identities WHERE organization_id = @OrganizationId AND user_id = @UserId",
                new { OrganizationId = organizationId, UserId = userId }, tx);
            await conn.ExecuteAsync("DELETE FROM scim_users WHERE organization_id = @OrganizationId AND user_id = @UserId",
                new { OrganizationId = organizationId, UserId = userId }, tx);
            var passwordHash = await conn.ExecuteScalarAsync<string?>(
                "SELECT password_hash FROM users WHERE id = @UserId FOR UPDATE", new { UserId = userId }, tx);
            var userDeleted = false;
            if (passwordHash is null)
            {
                var remaining = await conn.ExecuteScalarAsync<long>(
                    "SELECT count(*) FROM organization_members WHERE user_id = @UserId", new { UserId = userId }, tx);
                if (remaining == 0)
                {
                    await conn.ExecuteAsync("DELETE FROM users WHERE id = @UserId", new { UserId = userId }, tx);
                    userDeleted = true;
                }
            }
            await tx.CommitAsync(ct);
            return new(MembershipError.None, userDeleted);
        }

        var accessRequested = allProjects is not null || projectIds is not null;
        var targetAllProjects = current!.AllProjects;
        long[] targetProjectIds = [];
        if (targetRole is Roles.Owner or Roles.Admin)
        {
            if (projectIds is { Count: > 0 }) return new(MembershipError.InvalidProjectAccess, false);
            targetAllProjects = true;
        }
        else if (accessRequested)
        {
            var accessError = MembershipRules.NormalizeAccess(targetRole!, allProjects, projectIds, out targetAllProjects, out targetProjectIds);
            if (accessError != MembershipError.None) return new(accessError, false);
        }

        if (!targetAllProjects && accessRequested)
        {
            var ids = targetProjectIds;
            var valid = await conn.ExecuteScalarAsync<long>("""
                SELECT count(*) FROM projects
                WHERE organization_id = @OrganizationId AND id = ANY(@Ids)
                """, new { OrganizationId = organizationId, Ids = ids }, tx);
            if (valid != ids.Length) return new(MembershipError.InvalidProjectAccess, false);
        }

        await conn.ExecuteAsync("""
            UPDATE organization_members SET role = @Role, all_projects = @AllProjects
            WHERE organization_id = @OrganizationId AND user_id = @UserId
            """, new { Role = targetRole, AllProjects = targetAllProjects, OrganizationId = organizationId, UserId = userId }, tx);

        if (accessRequested || targetRole is Roles.Owner or Roles.Admin)
        {
            await conn.ExecuteAsync("DELETE FROM member_projects WHERE organization_id = @OrganizationId AND user_id = @UserId",
                new { OrganizationId = organizationId, UserId = userId }, tx);
            if (!targetAllProjects)
            {
                foreach (var targetProjectId in targetProjectIds)
                    await conn.ExecuteAsync("""
                        INSERT INTO member_projects (organization_id, user_id, project_id)
                        VALUES (@OrganizationId, @UserId, @ProjectId)
                        """, new { OrganizationId = organizationId, UserId = userId, ProjectId = targetProjectId }, tx);
            }
        }

        await tx.CommitAsync(ct);
        return new(MembershipError.None, false);
    }

    static async Task LockOrganizationAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long organizationId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock($1)", conn, tx);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = organizationId });
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
