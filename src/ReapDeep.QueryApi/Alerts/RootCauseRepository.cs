using Dapper;
using Npgsql;

namespace ReapDeep.QueryApi.Alerts;

public sealed class RootCauseRepository(NpgsqlDataSource db)
{
    internal sealed record RootCauseRecord(string Status, string? Result, string? Error, DateTime CreatedAt);

    internal async Task SaveAsync(long alertEventId, long projectId, string status, string? result, string? error, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            INSERT INTO alert_root_causes (alert_event_id, project_id, status, result, error)
            VALUES (@AlertEventId, @ProjectId, @Status, @Result::jsonb, @Error)
            ON CONFLICT (alert_event_id) DO NOTHING
            """, new { AlertEventId = alertEventId, ProjectId = projectId, Status = status, Result = result ?? "null", Error = error });
    }

    internal async Task<RootCauseRecord?> GetAsync(long projectId, long alertId, long eventId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<RootCauseRecord>("""
            SELECT rc.status, rc.result::text AS result, rc.error, rc.created_at
            FROM alert_root_causes rc
            JOIN alert_events e ON e.id = rc.alert_event_id AND e.project_id = rc.project_id
            JOIN alerts a ON a.id = e.alert_id
            WHERE rc.project_id = @ProjectId AND e.alert_id = @AlertId AND e.id = @EventId
            """, new { ProjectId = projectId, AlertId = alertId, EventId = eventId });
    }
}
