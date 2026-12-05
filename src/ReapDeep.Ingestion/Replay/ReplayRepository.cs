using Dapper;
using Npgsql;

namespace ReapDeep.Ingestion.Replay;

public sealed class ReplayRepository(NpgsqlDataSource db)
{
    public async Task UpsertAsync(long projectId, string sessionId, string windowId, int seq, string distinctId,
        DateTime startedAt, DateTime endedAt, int sizeBytes, long firstTimestamp, long lastTimestamp, string encoding, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync("""
            INSERT INTO replay_sessions (project_id, session_id, distinct_id, started_at, ended_at)
            VALUES (@ProjectId, @SessionId, @DistinctId, @StartedAt, @EndedAt)
            ON CONFLICT (project_id, session_id) DO UPDATE SET
                distinct_id = CASE WHEN EXCLUDED.distinct_id <> '' THEN EXCLUDED.distinct_id ELSE replay_sessions.distinct_id END,
                started_at = LEAST(replay_sessions.started_at, EXCLUDED.started_at),
                ended_at = GREATEST(replay_sessions.ended_at, EXCLUDED.ended_at),
                updated_at = now()
            """, new { ProjectId = projectId, SessionId = sessionId, DistinctId = distinctId, StartedAt = startedAt, EndedAt = endedAt }, tx);

        await conn.ExecuteAsync("""
            INSERT INTO replay_chunks (project_id, session_id, window_id, seq, size_bytes, first_timestamp, last_timestamp, encoding)
            VALUES (@ProjectId, @SessionId, @WindowId, @Seq, @SizeBytes, @FirstTimestamp, @LastTimestamp, @Encoding)
            ON CONFLICT (project_id, session_id, window_id, seq) DO UPDATE SET
                size_bytes = EXCLUDED.size_bytes,
                first_timestamp = EXCLUDED.first_timestamp,
                last_timestamp = EXCLUDED.last_timestamp,
                encoding = EXCLUDED.encoding
            """, new
        {
            ProjectId = projectId,
            SessionId = sessionId,
            WindowId = windowId,
            Seq = seq,
            SizeBytes = sizeBytes,
            FirstTimestamp = firstTimestamp,
            LastTimestamp = lastTimestamp,
            Encoding = encoding,
        }, tx);

        await conn.ExecuteAsync("""
            UPDATE replay_sessions s
            SET chunk_count = c.chunk_count, size_bytes = c.size_bytes, updated_at = now()
            FROM (
                SELECT count(*)::int AS chunk_count, COALESCE(sum(size_bytes), 0)::bigint AS size_bytes
                FROM replay_chunks
                WHERE project_id = @ProjectId AND session_id = @SessionId
            ) c
            WHERE s.project_id = @ProjectId AND s.session_id = @SessionId
            """, new { ProjectId = projectId, SessionId = sessionId }, tx);

        await tx.CommitAsync(ct);
    }
}
