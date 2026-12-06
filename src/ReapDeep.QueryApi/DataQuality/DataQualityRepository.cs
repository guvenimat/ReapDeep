using Dapper;
using Npgsql;
using ReapDeep.Analytics.DataQuality;

namespace ReapDeep.QueryApi.DataQuality;

public sealed class DataQualityRepository(NpgsqlDataSource db)
{
    internal sealed record EventDefinitionRecord(string Name, DateTime LastSeenAt, string Description);
    internal sealed record PropertyDefinitionRecord(string Scope, string Name, string? PropertyType, string[] ObservedTypes, DateTime LastSeenAt,
        string Description);

    public async Task<SchemaReport> GetSchemaAsync(long projectId, DateTime since, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var events = (await conn.QueryAsync<EventDefinitionRecord>("""
            SELECT name, last_seen_at, description FROM event_definitions
            WHERE project_id = @ProjectId AND last_seen_at >= @Since
            ORDER BY last_seen_at DESC, name
            """, new { ProjectId = projectId, Since = since })).AsList();
        var properties = (await conn.QueryAsync<PropertyDefinitionRecord>("""
            SELECT scope, name, property_type, observed_types, last_seen_at, description FROM property_definitions
            WHERE project_id = @ProjectId AND last_seen_at >= @Since
            ORDER BY last_seen_at DESC, name
            """, new { ProjectId = projectId, Since = since })).AsList();

        var similar = SchemaRules.FindSimilarEvents(events.Select(e => e.Name));
        var conflicts = SchemaRules.FindTypeConflicts(properties.Select(p => new TypeConflict(p.Scope, p.Name,
            [.. p.ObservedTypes.Distinct(StringComparer.Ordinal)], p.PropertyType)));
        var missingEvents = events.Where(e => e.Description.Length == 0).ToList();
        var missingProperties = properties.Where(p => p.Description.Length == 0).ToList();
        var missing = new MissingDescriptions(
            [.. missingEvents.Take(100).Select(e => e.Name)],
            [.. missingProperties.Take(100).Select(p => new PropertyRef(p.Scope, p.Name))],
            missingEvents.Count,
            missingProperties.Count);
        return new SchemaReport(similar, conflicts, missing);
    }

    public async Task<bool> UpdateEventDescriptionAsync(long projectId, string name, string description, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync("""
            UPDATE event_definitions SET description = @Description
            WHERE project_id = @ProjectId AND name = @Name
            """, new { ProjectId = projectId, Name = name, Description = description }) > 0;
    }

    public async Task<bool> UpdatePropertyDescriptionAsync(long projectId, string scope, string name, string description, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync("""
            UPDATE property_definitions SET description = @Description
            WHERE project_id = @ProjectId AND scope = @Scope AND name = @Name
            """, new { ProjectId = projectId, Scope = scope, Name = name, Description = description }) > 0;
    }

    public async Task<List<SensitiveFindingRow>> SensitiveAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<SensitiveFindingRow>("""
            SELECT id, scope, property, kind, example_event, hits, first_seen_at, last_seen_at
            FROM sensitive_data_findings WHERE project_id = @ProjectId ORDER BY last_seen_at DESC, id DESC
            """, new { ProjectId = projectId })).AsList();
    }

    public async Task<bool> DismissSensitiveAsync(long projectId, long id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync("DELETE FROM sensitive_data_findings WHERE project_id = @ProjectId AND id = @Id",
            new { ProjectId = projectId, Id = id }) > 0;
    }
}
