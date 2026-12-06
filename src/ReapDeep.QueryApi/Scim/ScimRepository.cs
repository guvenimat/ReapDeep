using Dapper;
using Npgsql;
using ReapDeep.QueryApi.Auth;

namespace ReapDeep.QueryApi.Scim;

public enum ScimCreateOutcome
{
    Created,
    Duplicate,
    DomainNotAllowed,
    EmailConflict,
}

public enum ScimMutationOutcome
{
    Done,
    NotFound,
    Protected,
    Duplicate,
}

public readonly record struct ScimMutationResult(ScimMutationOutcome Outcome, ScimRepository.ScimUserRow? Row);

public sealed class ScimRepository(NpgsqlDataSource db)
{
    public sealed record ScimTokenRecord(long Id, long OrganizationId);
    public sealed record ScimUserRow(long UserId, string Email, string Name, DateTime UserCreatedAt, string? MemberRole, DateTime? MemberCreatedAt,
        string? ExternalId, string? ScimRole, DateTime? ScimCreatedAt, DateTime? ScimUpdatedAt);
    public sealed record ScimUserStateRecord(long UserId, string Email, string Name, string? PasswordHash, bool SsoOnly, string? MemberRole,
        bool? MemberAllProjects, string? ScimRole, bool? ScimAllProjects, long[]? ScimProjectIds, long[]? MemberProjectIds, string? ExternalId,
        DateTime UserCreatedAt, DateTime? MemberCreatedAt, DateTime? ScimCreatedAt, DateTime? ScimUpdatedAt);

    const string VisibleCondition = "(m.user_id IS NOT NULL OR s.user_id IS NOT NULL)";

    const string VisibleSelect = """
        SELECT u.id AS user_id, u.email, u.name, u.created_at AS user_created_at,
               m.role AS member_role, m.created_at AS member_created_at,
               s.external_id, s.role AS scim_role, s.created_at AS scim_created_at, s.updated_at AS scim_updated_at
        FROM users u
        LEFT JOIN organization_members m ON m.user_id = u.id AND m.organization_id = @OrganizationId
        LEFT JOIN scim_users s ON s.user_id = u.id AND s.organization_id = @OrganizationId
        """;

    const string VisibleFrom = """
        FROM users u
        LEFT JOIN organization_members m ON m.user_id = u.id AND m.organization_id = @OrganizationId
        LEFT JOIN scim_users s ON s.user_id = u.id AND s.organization_id = @OrganizationId
        """;

    const string CountAll = "SELECT count(*) " + VisibleFrom + " WHERE " + VisibleCondition;
    const string PageAll = VisibleSelect + " WHERE " + VisibleCondition + " ORDER BY u.id LIMIT @Limit OFFSET @Offset";
    const string CountUserName = "SELECT count(*) " + VisibleFrom + " WHERE " + VisibleCondition + " AND u.email = @Value";
    const string PageUserName = VisibleSelect + " WHERE " + VisibleCondition + " AND u.email = @Value ORDER BY u.id LIMIT @Limit OFFSET @Offset";
    const string CountExternalId = "SELECT count(*) " + VisibleFrom + " WHERE " + VisibleCondition + " AND s.external_id = @Value";
    const string PageExternalId = VisibleSelect + " WHERE " + VisibleCondition + " AND s.external_id = @Value ORDER BY u.id LIMIT @Limit OFFSET @Offset";
    const string GetUser = VisibleSelect + " WHERE " + VisibleCondition + " AND u.id = @UserId";

    const string ExistingByEmail = """
        SELECT u.id AS user_id, u.email, u.name, u.password_hash, u.sso_only, u.created_at AS user_created_at,
               m.role AS member_role, m.all_projects AS member_all_projects, m.created_at AS member_created_at,
               s.role AS scim_role, s.all_projects AS scim_all_projects, s.project_ids AS scim_project_ids,
               s.external_id, s.created_at AS scim_created_at, s.updated_at AS scim_updated_at,
               COALESCE((SELECT array_agg(mp.project_id) FROM member_projects mp
                         WHERE mp.organization_id = @OrganizationId AND mp.user_id = u.id), '{}') AS member_project_ids
        FROM users u
        LEFT JOIN organization_members m ON m.user_id = u.id AND m.organization_id = @OrganizationId
        LEFT JOIN scim_users s ON s.user_id = u.id AND s.organization_id = @OrganizationId
        WHERE u.email = @Email
        FOR UPDATE OF u
        """;

    const string StateSelect = """
        SELECT u.id AS user_id, u.email, u.name, u.password_hash, u.sso_only, u.created_at AS user_created_at,
               m.role AS member_role, m.all_projects AS member_all_projects, m.created_at AS member_created_at,
               s.role AS scim_role, s.all_projects AS scim_all_projects, s.project_ids AS scim_project_ids,
               s.external_id, s.created_at AS scim_created_at, s.updated_at AS scim_updated_at,
               COALESCE((SELECT array_agg(mp.project_id) FROM member_projects mp
                         WHERE mp.organization_id = @OrganizationId AND mp.user_id = u.id), '{}') AS member_project_ids
        FROM users u
        LEFT JOIN organization_members m ON m.user_id = u.id AND m.organization_id = @OrganizationId
        LEFT JOIN scim_users s ON s.user_id = u.id AND s.organization_id = @OrganizationId
        WHERE u.id = @UserId AND (m.user_id IS NOT NULL OR s.user_id IS NOT NULL)
        FOR UPDATE OF u
        """;

    public async Task<ScimTokenRecord?> FindTokenAsync(string tokenHash, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<ScimTokenRecord>("""
            SELECT id, organization_id FROM scim_tokens WHERE token_hash = @TokenHash AND revoked_at IS NULL
            """, new { TokenHash = tokenHash });
    }

    public async Task TouchTokenAsync(long id, int seconds, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            UPDATE scim_tokens SET last_used_at = now()
            WHERE id = @Id AND (last_used_at IS NULL OR last_used_at < now() - @Seconds * interval '1 second')
            """, new { Id = id, Seconds = seconds });
    }

    public async Task<long> OrganizationIdAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<long>("SELECT organization_id FROM projects WHERE id = @ProjectId", new { ProjectId = projectId });
    }

    public async Task<List<ScimTokenRow>> ListTokensAsync(long organizationId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<ScimTokenRow>("""
            SELECT id, name, prefix, created_at, last_used_at, revoked_at FROM scim_tokens
            WHERE organization_id = @OrganizationId
            ORDER BY revoked_at IS NOT NULL, id DESC
            """, new { OrganizationId = organizationId })).AsList();
    }

    public async Task<ScimTokenRow?> CreateTokenAsync(long organizationId, string name, string tokenHash, string prefix, long createdBy, int maxTokens,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockOrganizationAsync(conn, tx, organizationId, ct);
        var active = await conn.ExecuteScalarAsync<long>("""
            SELECT count(*) FROM scim_tokens WHERE organization_id = @OrganizationId AND revoked_at IS NULL
            """, new { OrganizationId = organizationId }, tx);
        if (active >= maxTokens) return null;
        var id = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO scim_tokens (organization_id, name, token_hash, prefix, created_by)
            VALUES (@OrganizationId, @Name, @TokenHash, @Prefix, @CreatedBy) RETURNING id
            """, new { OrganizationId = organizationId, Name = name, TokenHash = tokenHash, Prefix = prefix, CreatedBy = createdBy }, tx);
        var row = await conn.QuerySingleAsync<ScimTokenRow>("""
            SELECT id, name, prefix, created_at, last_used_at, revoked_at FROM scim_tokens WHERE id = @Id
            """, new { Id = id }, tx);
        await tx.CommitAsync(ct);
        return row;
    }

    public async Task<bool> RevokeTokenAsync(long organizationId, long id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var changed = await conn.ExecuteAsync("""
            UPDATE scim_tokens SET revoked_at = COALESCE(revoked_at, now())
            WHERE id = @Id AND organization_id = @OrganizationId
            """, new { Id = id, OrganizationId = organizationId });
        return changed > 0;
    }

    public async Task<(int Total, List<ScimUserRow> Rows)> ListUsersAsync(long organizationId, ScimFilter? filter, int offset, int limit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var (countSql, pageSql, value) = filter?.Attribute switch
        {
            ScimFilterAttribute.UserName => (CountUserName, PageUserName, (string?)filter.Value.ToLowerInvariant()),
            ScimFilterAttribute.ExternalId => (CountExternalId, PageExternalId, (string?)filter.Value),
            _ => (CountAll, PageAll, null),
        };
        var total = await conn.ExecuteScalarAsync<long>(countSql, new { OrganizationId = organizationId, Value = value });
        if (limit == 0 || total == 0) return ((int)Math.Min(total, int.MaxValue), []);
        var rows = await conn.QueryAsync<ScimUserRow>(pageSql, new { OrganizationId = organizationId, Value = value, Limit = limit, Offset = offset });
        return ((int)Math.Min(total, int.MaxValue), rows.AsList());
    }

    public async Task<ScimUserRow?> GetUserAsync(long organizationId, long userId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<ScimUserRow>(GetUser, new { OrganizationId = organizationId, UserId = userId });
    }

    public async Task<(ScimCreateOutcome Outcome, long UserId)> CreateUserAsync(long organizationId, string email, string name, string? externalId, bool active,
        CancellationToken ct)
    {
        var (outcome, userId) = await CreateAttemptAsync(organizationId, email, name, externalId, active, ct);
        if (outcome == ScimCreateOutcome.EmailConflict)
            (outcome, userId) = await CreateAttemptAsync(organizationId, email, name, externalId, active, ct);
        return (outcome == ScimCreateOutcome.EmailConflict ? ScimCreateOutcome.Duplicate : outcome, userId);
    }

    async Task<(ScimCreateOutcome Outcome, long UserId)> CreateAttemptAsync(long organizationId, string email, string name, string? externalId, bool active,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockOrganizationAsync(conn, tx, organizationId, ct);
        try
        {
            var hasDomains = await conn.ExecuteScalarAsync<bool>("""
                SELECT EXISTS (SELECT 1 FROM organization_sso_domains WHERE organization_id = @OrganizationId)
                """, new { OrganizationId = organizationId }, tx);
            if (hasDomains)
            {
                var allowed = await conn.ExecuteScalarAsync<bool>("""
                    SELECT EXISTS (SELECT 1 FROM organization_sso_domains WHERE organization_id = @OrganizationId AND domain = @Domain)
                    """, new { OrganizationId = organizationId, Domain = ScimRules.DomainOfEmail(email) }, tx);
                if (!allowed) return (ScimCreateOutcome.DomainNotAllowed, 0);
            }
            var role = await conn.ExecuteScalarAsync<string?>("""
                SELECT default_role FROM organization_sso WHERE organization_id = @OrganizationId AND protocol = 'oidc'
                """, new { OrganizationId = organizationId }, tx) ?? Roles.Viewer;
            if (role is not (Roles.Editor or Roles.Viewer)) role = Roles.Viewer;

            var existing = await conn.QuerySingleOrDefaultAsync<ScimUserStateRecord>(ExistingByEmail,
                new { OrganizationId = organizationId, Email = email }, tx);
            long userId;
            if (existing is not null)
            {
                if (existing.MemberRole is not null || existing.ScimRole is not null) return (ScimCreateOutcome.Duplicate, existing.UserId);
                userId = existing.UserId;
            }
            else
            {
                userId = await conn.ExecuteScalarAsync<long>("""
                    INSERT INTO users (email, name, password_hash, sso_only) VALUES (@Email, @Name, NULL, true) RETURNING id
                    """, new { Email = email, Name = name }, tx);
            }
            await conn.ExecuteAsync("""
                INSERT INTO scim_users (organization_id, user_id, external_id, role, all_projects, project_ids)
                VALUES (@OrganizationId, @UserId, @ExternalId, @Role, true, '{}')
                ON CONFLICT (organization_id, user_id) DO UPDATE SET
                    external_id = EXCLUDED.external_id,
                    updated_at = now()
                """, new { OrganizationId = organizationId, UserId = userId, ExternalId = externalId, Role = role }, tx);
            if (active)
            {
                await conn.ExecuteAsync("""
                    INSERT INTO organization_members (organization_id, user_id, role, all_projects)
                    VALUES (@OrganizationId, @UserId, @Role, true)
                    ON CONFLICT DO NOTHING
                    """, new { OrganizationId = organizationId, UserId = userId, Role = role }, tx);
            }
            await tx.CommitAsync(ct);
            return (ScimCreateOutcome.Created, userId);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return (ScimRules.IsEmailConflict(ex.SqlState, ex.ConstraintName) ? ScimCreateOutcome.EmailConflict : ScimCreateOutcome.Duplicate, 0);
        }
    }

    public async Task<ScimMutationResult> SetActiveAsync(long organizationId, long userId, bool active, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockOrganizationAsync(conn, tx, organizationId, ct);
        var state = await LoadStateAsync(conn, tx, organizationId, userId, ct);
        if (state is null) return new(ScimMutationOutcome.NotFound, null);
        if (ScimRules.IsProtected(state.MemberRole)) return new(ScimMutationOutcome.Protected, null);
        if (active) await ReactivateAsync(conn, tx, organizationId, userId, state, ct);
        else await DeactivateAsync(conn, tx, organizationId, userId, state, ct);
        var row = await ReadRowAsync(conn, tx, organizationId, userId, ct);
        await tx.CommitAsync(ct);
        return new(row is null ? ScimMutationOutcome.NotFound : ScimMutationOutcome.Done, row);
    }

    public async Task<ScimMutationResult> UpdateProfileAsync(long organizationId, long userId, bool displayNameSet, string? displayName, bool externalIdSet,
        string? externalId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockOrganizationAsync(conn, tx, organizationId, ct);
        var state = await LoadStateAsync(conn, tx, organizationId, userId, ct);
        if (state is null) return new(ScimMutationOutcome.NotFound, null);
        if (ScimRules.IsProtected(state.MemberRole)) return new(ScimMutationOutcome.Protected, null);
        try
        {
            if (displayNameSet)
            {
                await conn.ExecuteAsync("UPDATE users SET name = @Name WHERE id = @UserId", new { Name = displayName, UserId = userId }, tx);
            }
            var role = state.ScimRole ?? (state.MemberRole is Roles.Admin or Roles.Owner ? Roles.Viewer : state.MemberRole ?? Roles.Viewer);
            if (role is not (Roles.Editor or Roles.Viewer)) role = Roles.Viewer;
            var allProjects = state.ScimAllProjects ?? state.MemberAllProjects ?? true;
            var projectIds = state.ScimProjectIds ?? state.MemberProjectIds ?? [];
            await conn.ExecuteAsync("""
                INSERT INTO scim_users (organization_id, user_id, external_id, role, all_projects, project_ids)
                VALUES (@OrganizationId, @UserId, @ExternalId, @Role, @AllProjects, @ProjectIds)
                ON CONFLICT (organization_id, user_id) DO UPDATE SET
                    external_id = CASE WHEN @ExternalIdSet THEN EXCLUDED.external_id ELSE scim_users.external_id END,
                    updated_at = now()
                """, new { OrganizationId = organizationId, UserId = userId, ExternalId = externalId, ExternalIdSet = externalIdSet, Role = role,
                AllProjects = allProjects, ProjectIds = projectIds }, tx);
            var row = await ReadRowAsync(conn, tx, organizationId, userId, ct);
            await tx.CommitAsync(ct);
            return new(ScimMutationOutcome.Done, row);
        }
        catch (PostgresException ex) when (ScimRules.IsExternalIdConflict(ex.SqlState, ex.ConstraintName))
        {
            return new(ScimMutationOutcome.Duplicate, null);
        }
    }

    public async Task<ScimMutationOutcome> DeleteAsync(long organizationId, long userId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockOrganizationAsync(conn, tx, organizationId, ct);
        var state = await LoadStateAsync(conn, tx, organizationId, userId, ct);
        if (state is null) return ScimMutationOutcome.NotFound;
        if (ScimRules.IsProtected(state.MemberRole)) return ScimMutationOutcome.Protected;
        if (state.MemberRole is not null) await RemoveMembershipAsync(conn, tx, organizationId, userId, ct);
        await conn.ExecuteAsync("DELETE FROM scim_users WHERE organization_id = @OrganizationId AND user_id = @UserId",
            new { OrganizationId = organizationId, UserId = userId }, tx);
        if (state.SsoOnly && state.PasswordHash is null)
        {
            var remaining = await conn.ExecuteScalarAsync<long>("""
                SELECT count(*) FROM organization_members WHERE user_id = @UserId
                """, new { UserId = userId }, tx);
            if (remaining == 0)
                await conn.ExecuteAsync("DELETE FROM users WHERE id = @UserId", new { UserId = userId }, tx);
        }
        await tx.CommitAsync(ct);
        return ScimMutationOutcome.Done;
    }

    static async Task<ScimUserStateRecord?> LoadStateAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long organizationId, long userId,
        CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<ScimUserStateRecord>(StateSelect, new { OrganizationId = organizationId, UserId = userId }, tx);

    static async Task<ScimUserRow?> ReadRowAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long organizationId, long userId, CancellationToken ct) =>
        await conn.QuerySingleOrDefaultAsync<ScimUserRow>(GetUser, new { OrganizationId = organizationId, UserId = userId }, tx);

    static async Task DeactivateAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long organizationId, long userId, ScimUserStateRecord state,
        CancellationToken ct)
    {
        if (state.MemberRole is not null)
        {
            var role = state.MemberRole is Roles.Editor or Roles.Viewer ? state.MemberRole : Roles.Viewer;
            await conn.ExecuteAsync("""
                INSERT INTO scim_users (organization_id, user_id, external_id, role, all_projects, project_ids)
                VALUES (@OrganizationId, @UserId, @ExternalId, @Role, @AllProjects, @ProjectIds)
                ON CONFLICT (organization_id, user_id) DO UPDATE SET
                    role = EXCLUDED.role,
                    all_projects = EXCLUDED.all_projects,
                    project_ids = EXCLUDED.project_ids,
                    updated_at = now()
                """, new { OrganizationId = organizationId, UserId = userId, ExternalId = state.ExternalId, Role = role,
                AllProjects = state.MemberAllProjects ?? true, ProjectIds = state.MemberProjectIds ?? [] }, tx);
            await RemoveMembershipAsync(conn, tx, organizationId, userId, ct);
            return;
        }
        await conn.ExecuteAsync("""
            UPDATE scim_users SET updated_at = now() WHERE organization_id = @OrganizationId AND user_id = @UserId
            """, new { OrganizationId = organizationId, UserId = userId }, tx);
    }

    static async Task ReactivateAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long organizationId, long userId, ScimUserStateRecord state,
        CancellationToken ct)
    {
        if (state.MemberRole is null)
        {
            var role = state.ScimRole ?? Roles.Viewer;
            if (role is not (Roles.Editor or Roles.Viewer)) role = Roles.Viewer;
            var allProjects = state.ScimAllProjects ?? true;
            await conn.ExecuteAsync("""
                INSERT INTO organization_members (organization_id, user_id, role, all_projects)
                VALUES (@OrganizationId, @UserId, @Role, @AllProjects)
                ON CONFLICT DO NOTHING
                """, new { OrganizationId = organizationId, UserId = userId, Role = role, AllProjects = allProjects }, tx);
            if (!allProjects)
            {
                var projectIds = state.ScimProjectIds ?? [];
                foreach (var projectId in projectIds)
                {
                    await conn.ExecuteAsync("""
                        INSERT INTO member_projects (organization_id, user_id, project_id)
                        SELECT @OrganizationId, @UserId, p.id FROM projects p
                        WHERE p.id = @ProjectId AND p.organization_id = @OrganizationId
                        ON CONFLICT DO NOTHING
                        """, new { OrganizationId = organizationId, UserId = userId, ProjectId = projectId }, tx);
                }
            }
        }
        if (state.ScimRole is null)
        {
            var role = state.MemberRole is Roles.Editor or Roles.Viewer ? state.MemberRole : Roles.Viewer;
            var allProjects = state.MemberAllProjects ?? true;
            var projectIds = allProjects ? [] : state.MemberProjectIds ?? [];
            await conn.ExecuteAsync("""
                INSERT INTO scim_users (organization_id, user_id, external_id, role, all_projects, project_ids)
                VALUES (@OrganizationId, @UserId, @ExternalId, @Role, @AllProjects, @ProjectIds)
                ON CONFLICT (organization_id, user_id) DO NOTHING
                """, new { OrganizationId = organizationId, UserId = userId, ExternalId = state.ExternalId, Role = role,
                AllProjects = allProjects, ProjectIds = projectIds }, tx);
        }
        await conn.ExecuteAsync("""
            UPDATE scim_users SET updated_at = now() WHERE organization_id = @OrganizationId AND user_id = @UserId
            """, new { OrganizationId = organizationId, UserId = userId }, tx);
    }

    static async Task RemoveMembershipAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long organizationId, long userId, CancellationToken ct)
    {
        await conn.ExecuteAsync("DELETE FROM organization_members WHERE organization_id = @OrganizationId AND user_id = @UserId",
            new { OrganizationId = organizationId, UserId = userId }, tx);
        await conn.ExecuteAsync("DELETE FROM user_identities WHERE organization_id = @OrganizationId AND user_id = @UserId",
            new { OrganizationId = organizationId, UserId = userId }, tx);
    }

    static async Task LockOrganizationAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long organizationId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock($1)", conn, tx);
        command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = organizationId });
        await command.ExecuteNonQueryAsync(ct);
    }
}
