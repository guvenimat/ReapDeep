using Dapper;
using Npgsql;
using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Ai;

public sealed class AiAccessRepository(NpgsqlDataSource db) : IAiAccessStore
{
    public sealed record AccessRecord(long OrganizationId, string OrganizationName, bool PlatformEnabled, string PlatformFeatures, bool CustomerEnabled,
        string CustomerFeatures, int Projects, int Members, string? Provider)
    {
        public AiAccessState ToState() => new(OrganizationId, OrganizationName, PlatformEnabled, Split(PlatformFeatures), CustomerEnabled, Split(CustomerFeatures), Provider);
    }

    const string Select = """
        SELECT o.id AS organization_id, o.name AS organization_name,
               COALESCE(a.platform_enabled, false) AS platform_enabled,
               array_to_string(COALESCE(a.platform_features, '{}'::text[]), ',') AS platform_features,
               COALESCE(a.customer_enabled, true) AS customer_enabled,
               array_to_string(COALESCE(a.customer_features, '{experiment_explain,insight_explain,query,digest}'::text[]), ',') AS customer_features,
               (SELECT count(*)::int FROM projects p WHERE p.organization_id = o.id) AS projects,
               (SELECT count(*)::int FROM organization_members m WHERE m.organization_id = o.id) AS members,
               a.provider AS provider
        FROM organizations o LEFT JOIN organization_ai a ON a.organization_id = o.id
        """;

    public async Task<AiAccessState?> ForProjectAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<AccessRecord>(Select + " WHERE o.id = (SELECT organization_id FROM projects WHERE id = @Id)", new { Id = projectId });
        return row?.ToState();
    }

    public async Task<List<AccessRecord>> ListAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<AccessRecord>(Select + " ORDER BY lower(o.name), o.id")).AsList();
    }

    public async Task<bool> SetPlatformAsync(long organizationId, bool enabled, string[] features, bool setProvider, string? provider, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync("""
            INSERT INTO organization_ai (organization_id, platform_enabled, platform_features, provider)
            SELECT id, @Enabled, @Features, CASE WHEN @SetProvider THEN @Provider ELSE NULL END
            FROM organizations WHERE id = @Id
            ON CONFLICT (organization_id) DO UPDATE SET platform_enabled = EXCLUDED.platform_enabled,
                platform_features = EXCLUDED.platform_features,
                provider = CASE WHEN @SetProvider THEN EXCLUDED.provider ELSE organization_ai.provider END,
                updated_at = now()
            """, new { Id = organizationId, Enabled = enabled, Features = features, SetProvider = setProvider, Provider = provider }) > 0;
    }

    public async Task SetCustomerAsync(long organizationId, bool enabled, string[] features, bool setProvider, string? provider, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            INSERT INTO organization_ai (organization_id, customer_enabled, customer_features, provider)
            VALUES (@Id, @Enabled, @Features, CASE WHEN @SetProvider THEN @Provider ELSE NULL END)
            ON CONFLICT (organization_id) DO UPDATE SET customer_enabled = EXCLUDED.customer_enabled,
                customer_features = EXCLUDED.customer_features,
                provider = CASE WHEN @SetProvider THEN EXCLUDED.provider ELSE organization_ai.provider END,
                updated_at = now()
            """, new { Id = organizationId, Enabled = enabled, Features = features, SetProvider = setProvider, Provider = provider });
    }

    public sealed record AuditRecord(long Id, string ActorEmail, long? OrganizationId, string OrganizationName, string Action, string BeforeState,
        string AfterState, DateTime CreatedAt);

    public async Task AuditAsync(string actor, long organizationId, string organizationName, string action, string before, string after, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO platform_audit (actor_email, organization_id, organization_name, action, before_state, after_state)
            VALUES ($1, $2, $3, $4, $5::jsonb, $6::jsonb)
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = actor });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = organizationId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = organizationName });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = action });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = before });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = after });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<PlatformAuditEntry>> AuditLogAsync(int limit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<AuditRecord>("""
            SELECT id, actor_email, organization_id, organization_name, action, before_state::text AS before_state, after_state::text AS after_state, created_at
            FROM platform_audit ORDER BY created_at DESC, id DESC LIMIT @Limit
            """, new { Limit = limit });
        return [.. rows.Select(r => new PlatformAuditEntry(r.Id, r.ActorEmail, r.OrganizationId, r.OrganizationName, r.Action,
            System.Text.Json.JsonDocument.Parse(r.BeforeState).RootElement.Clone(), System.Text.Json.JsonDocument.Parse(r.AfterState).RootElement.Clone(), r.CreatedAt))];
    }

    static List<string> Split(string text) => [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    public async Task<int> CountCallAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<int>("""
            INSERT INTO ai_usage (project_id, day, calls) VALUES (@ProjectId, (now() AT TIME ZONE 'UTC')::date, 1)
            ON CONFLICT (project_id, day) DO UPDATE SET calls = ai_usage.calls + 1
            RETURNING calls
            """, new { ProjectId = projectId });
    }
}
