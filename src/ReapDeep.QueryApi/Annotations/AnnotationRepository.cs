using Dapper;
using Npgsql;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Annotations;

public sealed class AnnotationRepository(NpgsqlDataSource db)
{
    internal sealed record AnnotationRecord(long Id, string Day, string Content, string? CreatedBy, DateTime CreatedAt)
    {
        public AnnotationRow ToContract() => new(Id, Day, Content, CreatedBy, CreatedAt);
    }

    const string Select = """
        SELECT a.id, a.day::text AS day, a.content, u.email AS created_by, a.created_at
        FROM annotations a LEFT JOIN users u ON u.id = a.created_by
        """;

    public async Task<List<AnnotationRow>> ListAsync(long projectId, string from, string to, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<AnnotationRecord>(Select + """
             WHERE a.project_id = @ProjectId AND a.day >= @From::date AND a.day <= @To::date ORDER BY a.day, a.id LIMIT 500
            """, new { ProjectId = projectId, From = from, To = to });
        return rows.Select(r => r.ToContract()).ToList();
    }

    public async Task<AnnotationRow> CreateAsync(long projectId, string day, string content, long createdBy, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var id = await conn.ExecuteScalarAsync<long>("""
            INSERT INTO annotations (project_id, day, content, created_by) VALUES (@ProjectId, @Day::date, @Content, @CreatedBy) RETURNING id
            """, new { ProjectId = projectId, Day = day, Content = content, CreatedBy = createdBy });
        return (await conn.QuerySingleAsync<AnnotationRecord>(Select + " WHERE a.id = @Id", new { Id = id })).ToContract();
    }

    public async Task<bool> DeleteAsync(long projectId, long id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync("DELETE FROM annotations WHERE project_id = @ProjectId AND id = @Id", new { ProjectId = projectId, Id = id }) > 0;
    }
}
