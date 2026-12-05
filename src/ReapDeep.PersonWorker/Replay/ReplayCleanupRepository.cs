using Dapper;
using Npgsql;

namespace ReapDeep.PersonWorker.Replay;

public sealed class ReplayCleanupRepository(NpgsqlDataSource db)
{
    public sealed record ReplaySessionRecord(long ProjectId, string SessionId);

    public async Task MarkExpiredAsync(DateTime cutoff, int batch, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            WITH due AS (
                SELECT project_id, session_id
                FROM replay_sessions
                WHERE deleted_at IS NULL AND ended_at < @Cutoff
                ORDER BY ended_at
                LIMIT @Batch
                FOR UPDATE SKIP LOCKED
            )
            UPDATE replay_sessions s SET deleted_at = now(), updated_at = now()
            FROM due
            WHERE s.project_id = due.project_id AND s.session_id = due.session_id
            """, new { Cutoff = cutoff, Batch = batch });
    }

    public async Task<List<ReplaySessionRecord>> ClaimDeletedAsync(int batch, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<ReplaySessionRecord>("""
            SELECT project_id, session_id
            FROM replay_sessions
            WHERE deleted_at IS NOT NULL
            ORDER BY updated_at
            LIMIT @Batch
            FOR UPDATE SKIP LOCKED
            """, new { Batch = batch });
        return rows.AsList();
    }

    public async Task DeleteSessionAsync(long projectId, string sessionId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            DELETE FROM replay_sessions WHERE project_id = @ProjectId AND session_id = @SessionId AND deleted_at IS NOT NULL
            """, new { ProjectId = projectId, SessionId = sessionId });
    }
}
