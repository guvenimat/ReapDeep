using Dapper;
using Npgsql;
using ReapDeep.Analytics.Sql;

namespace ReapDeep.QueryApi.Metadata;

public sealed class MetadataRepository(NpgsqlDataSource db)
{
    internal sealed record PropertyRecord(string Scope, string Name, string? PropertyType, DateTime LastSeenAt, string Description);
    internal sealed record GroupPropertyRecord(string Name, string[] Properties);

    public async Task<MetadataResponse> GetAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var events = await conn.QueryAsync<EventDefinition>(
            "SELECT name, last_seen_at, description FROM event_definitions WHERE project_id = @ProjectId ORDER BY last_seen_at DESC, name LIMIT 2000",
            new { ProjectId = projectId });
        var properties = (await conn.QueryAsync<PropertyRecord>("""
            SELECT scope, name, property_type, last_seen_at, description FROM property_definitions
            WHERE project_id = @ProjectId AND column_name IS NULL ORDER BY last_seen_at DESC, name LIMIT 5000
            """, new { ProjectId = projectId })).AsList();

        List<PropertyDefinition> Of(string scope) =>
            properties.Where(p => p.Scope == scope).Select(p => new PropertyDefinition(p.Name, p.PropertyType, p.LastSeenAt, p.Description)).ToList();

        var groupTypes = (await conn.QueryAsync<GroupPropertyRecord>("""
            WITH keys AS (
                SELECT g.group_type, k.key,
                       row_number() OVER (PARTITION BY g.group_type ORDER BY k.key) AS rn
                FROM groups g
                CROSS JOIN LATERAL jsonb_object_keys(g.properties) AS k(key)
                WHERE g.project_id = @ProjectId
                GROUP BY g.group_type, k.key
            )
            SELECT gt.name,
                   COALESCE(array_agg(k.key ORDER BY k.key) FILTER (WHERE k.rn <= 200), '{}') AS properties
            FROM group_types gt
            LEFT JOIN keys k ON k.group_type = gt.name
            WHERE gt.project_id = @ProjectId AND gt.deleted_at IS NULL
            GROUP BY gt.name
            ORDER BY gt.name
            """, new { ProjectId = projectId })).AsList();

        var columns = ColumnMapper.EventColumns.Select(c => c.StartsWith("utm_", StringComparison.Ordinal) ? c : "$" + c).Order().ToList();
        return new MetadataResponse(events.AsList(), columns, Of("event"), Of("person"),
            groupTypes.Select(g => new GroupTypeMetadata(g.Name, g.Properties.ToList())).ToList());
    }
}
