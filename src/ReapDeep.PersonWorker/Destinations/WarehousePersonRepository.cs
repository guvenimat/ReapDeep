using Dapper;
using Npgsql;

namespace ReapDeep.PersonWorker.Destinations;

public sealed record WarehousePersonRecord(
    Guid Id,
    bool IsIdentified,
    string Properties,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    string[] DistinctIds);

public sealed class WarehousePersonRepository(NpgsqlDataSource db)
{
    public const string PageSql = """
        SELECT p.id,
               p.is_identified,
               p.properties::text AS properties,
               p.created_at,
               p.updated_at,
               COALESCE(
                   array_agg(d.distinct_id ORDER BY d.distinct_id)
                       FILTER (WHERE d.distinct_id IS NOT NULL),
                   '{}') AS distinct_ids
        FROM persons p
        LEFT JOIN person_distinct_ids d
               ON d.project_id = p.project_id
              AND d.person_id = p.id
        WHERE p.project_id = @ProjectId
          AND p.is_deleted = false
          AND p.id > @AfterId
        GROUP BY p.id, p.is_identified, p.properties, p.created_at, p.updated_at
        ORDER BY p.id
        LIMIT @Limit
        """;

    public async Task<List<WarehousePersonRecord>> ReadPageAsync(long projectId, Guid afterId, int limit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<WarehousePersonRecord>(PageSql,
            new { ProjectId = projectId, AfterId = afterId, Limit = limit })).AsList();
    }
}
