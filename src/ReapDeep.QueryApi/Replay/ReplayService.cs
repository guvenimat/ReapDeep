using ReapDeep.Analytics;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.Replay;

namespace ReapDeep.QueryApi.Replay;

public sealed class ReplayService(ReplayRepository recordings, EventService events, IObjectStore? store, ReplayOptions options)
{
    public async Task<ReplaySessionsResponse> ListAsync(ProjectContext project, string? from, string? to, string? distinctId, Guid? personId,
        string? cursor, CancellationToken ct)
    {
        var range = TimeRange.Parse(from, to, project.TimeZone, TimeSpan.FromDays(7));
        var keyset = cursor is null ? (ReplayCursor?)null : ReplayCursor.Decode(cursor);
        var rows = await recordings.ListAsync(project.ProjectId, range.FromUtc, range.ToUtc, distinctId, personId, keyset, 50, ct);
        return new ReplaySessionsResponse(rows.Select(ToRow).ToList(), rows.Count == 50 ? new ReplayCursor(rows[^1].StartedAt, rows[^1].SessionId).Encode() : null);
    }

    public async Task<ReplaySessionDetail?> GetAsync(ProjectContext project, string sessionId, CancellationToken ct)
    {
        var session = await recordings.GetAsync(project.ProjectId, sessionId, ct);
        if (session is null) return null;
        var chunks = await recordings.ChunksAsync(project.ProjectId, sessionId, null, 0, null, ct);
        return new ReplaySessionDetail(ToRow(session), chunks.Select(ToChunk).ToList());
    }

    public async Task<ObjectStoreObject?> ChunkAsync(ProjectContext project, string sessionId, string windowId, int seq, CancellationToken ct)
    {
        if (await recordings.GetAsync(project.ProjectId, sessionId, ct) is null) return null;
        if (await recordings.ChunkAsync(project.ProjectId, sessionId, windowId, seq, ct) is null) return null;
        return store is null ? null : await store.GetAsync(ReplayObjectKey.Chunk(project.ProjectId, sessionId, windowId, seq), ct);
    }

    public async Task<ReplayChunksResponse?> BatchAsync(ProjectContext project, string sessionId, string windowId, int fromSeq, int? maxBytes,
        CancellationToken ct)
    {
        if (await recordings.GetAsync(project.ProjectId, sessionId, ct) is null) return null;
        var chunks = await recordings.ChunksAsync(project.ProjectId, sessionId, windowId, fromSeq, 1000, ct);
        if (chunks.Count == 0) return null;
        var limit = Math.Clamp(maxBytes ?? options.BatchMaxBytes, 1, options.BatchMaxBytes);
        var selected = new List<(ReplayRepository.ReplayChunkRecord Chunk, byte[] Data)>();
        var total = 0L;
        foreach (var chunk in chunks)
        {
            if (selected.Count > 0 && total + chunk.SizeBytes > limit) break;
            if (store is null) return null;
            var value = await store.GetAsync(ReplayObjectKey.Chunk(project.ProjectId, sessionId, windowId, chunk.Seq), ct);
            if (value is null) return null;
            selected.Add((chunk, value.Data));
            total += chunk.SizeBytes;
        }
        var next = chunks.Count > selected.Count ? chunks[selected.Count].Seq : (int?)null;
        return new ReplayChunksResponse(
            selected.Select(item => new ReplayChunkData(item.Chunk.Seq, item.Chunk.Encoding, item.Chunk.FirstTimestamp, item.Chunk.LastTimestamp,
                Convert.ToBase64String(item.Data))).ToList(),
            next);
    }

    public async Task<ReapDeep.QueryApi.Analytics.EventsResponse?> EventsAsync(ProjectContext project, string sessionId, CancellationToken ct)
    {
        var session = await recordings.GetAsync(project.ProjectId, sessionId, ct);
        if (session is null) return null;
        var from = session.StartedAt.AddMinutes(-1);
        var to = session.EndedAt.AddMinutes(1);
        return await events.ListBySessionAsync(project, sessionId, from, to, 1000, ct);
    }

    public Task<bool> DeleteAsync(ProjectContext project, string sessionId, CancellationToken ct) =>
        recordings.MarkDeletedAsync(project.ProjectId, sessionId, ct);

    static ReplaySessionRow ToRow(ReplayRepository.ReplaySessionRecord row) =>
        new(row.SessionId, row.DistinctId, row.StartedAt, row.EndedAt, row.ChunkCount, row.SizeBytes, Math.Round((row.EndedAt - row.StartedAt).TotalSeconds, 1));

    static ReplayChunkRow ToChunk(ReplayRepository.ReplayChunkRecord row) =>
        new(row.Seq, row.WindowId, row.SizeBytes, row.FirstTimestamp, row.LastTimestamp, row.Encoding);
}
