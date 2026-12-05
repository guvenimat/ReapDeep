namespace ReapDeep.QueryApi.Replay;

public sealed record ReplaySessionRow(string SessionId, string DistinctId, DateTime StartedAt, DateTime EndedAt, int ChunkCount, long SizeBytes, double DurationSeconds);

public sealed record ReplayChunkRow(int Seq, string WindowId, int SizeBytes, long FirstTimestamp, long LastTimestamp, string Encoding);

public sealed record ReplaySessionsResponse(List<ReplaySessionRow> Recordings, string? NextCursor);

public sealed record ReplaySessionDetail(ReplaySessionRow Recording, List<ReplayChunkRow> Chunks);

public sealed record ReplayChunkData(int Seq, string Encoding, long FirstTimestamp, long LastTimestamp, string Data);

public sealed record ReplayChunksResponse(List<ReplayChunkData> Chunks, int? NextSeq);

public sealed record ReplayEventsResponse(List<ReapDeep.QueryApi.Analytics.EventRow> Events, double TookMs);
