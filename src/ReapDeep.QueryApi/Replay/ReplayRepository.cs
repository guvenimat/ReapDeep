using Dapper;
using Npgsql;

namespace ReapDeep.QueryApi.Replay;

public sealed class ReplayRepository(NpgsqlDataSource db)
{
    public sealed record ReplaySessionRecord(string SessionId, string DistinctId, DateTime StartedAt, DateTime EndedAt, int ChunkCount, long SizeBytes);

    public sealed record ReplayChunkRecord(int Seq, string WindowId, int SizeBytes, long FirstTimestamp, long LastTimestamp, string Encoding);

    const string SessionSelect = """
        SELECT session_id, distinct_id, started_at, ended_at, chunk_count, size_bytes
        FROM replay_sessions
        WHERE project_id = @ProjectId AND deleted_at IS NULL
        """;

    public async Task<List<ReplaySessionRecord>> ListAsync(long projectId, DateTime fromUtc, DateTime toUtc, string? distinctId, Guid? personId,
        ReplayCursor? cursor, int limit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<ReplaySessionRecord>(SessionSelect + """

              AND started_at >= @FromUtc AND started_at < @ToUtc
              AND (@DistinctId::text IS NULL OR distinct_id = @DistinctId::text)
              AND (@PersonId::uuid IS NULL OR EXISTS (
                  SELECT 1 FROM person_distinct_ids d
                  WHERE d.project_id = @ProjectId AND d.distinct_id = replay_sessions.distinct_id AND d.person_id = @PersonId::uuid))
              AND (@CursorStartedAt::timestamptz IS NULL OR (started_at, session_id) < (@CursorStartedAt::timestamptz, @CursorSessionId::text))
            ORDER BY started_at DESC, session_id DESC
            LIMIT @Limit
            """, new
        {
            ProjectId = projectId,
            FromUtc = fromUtc,
            ToUtc = toUtc,
            DistinctId = distinctId,
            PersonId = personId,
            CursorStartedAt = cursor?.StartedAt,
            CursorSessionId = cursor?.SessionId,
            Limit = limit,
        });
        return rows.AsList();
    }

    public async Task<ReplaySessionRecord?> GetAsync(long projectId, string sessionId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<ReplaySessionRecord>(SessionSelect + " AND session_id = @SessionId", new { ProjectId = projectId, SessionId = sessionId });
    }

    public async Task<List<ReplayChunkRecord>> ChunksAsync(long projectId, string sessionId, string? windowId, int fromSeq, int? limit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<ReplayChunkRecord>("""
            SELECT seq, window_id, size_bytes, first_timestamp, last_timestamp, encoding
            FROM replay_chunks
            WHERE project_id = @ProjectId AND session_id = @SessionId
              AND (@WindowId::text IS NULL OR window_id = @WindowId::text)
              AND seq >= @FromSeq
            ORDER BY window_id, seq
            LIMIT @Limit
            """, new { ProjectId = projectId, SessionId = sessionId, WindowId = windowId, FromSeq = fromSeq, Limit = limit });
        return rows.AsList();
    }

    public async Task<ReplayChunkRecord?> ChunkAsync(long projectId, string sessionId, string windowId, int seq, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<ReplayChunkRecord>("""
            SELECT seq, window_id, size_bytes, first_timestamp, last_timestamp, encoding
            FROM replay_chunks
            WHERE project_id = @ProjectId AND session_id = @SessionId AND window_id = @WindowId AND seq = @Seq
            """, new { ProjectId = projectId, SessionId = sessionId, WindowId = windowId, Seq = seq });
    }

    public async Task<bool> MarkDeletedAsync(long projectId, string sessionId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.ExecuteAsync("""
            UPDATE replay_sessions SET deleted_at = now(), updated_at = now()
            WHERE project_id = @ProjectId AND session_id = @SessionId AND deleted_at IS NULL
            """, new { ProjectId = projectId, SessionId = sessionId });
        return rows > 0;
    }
}
