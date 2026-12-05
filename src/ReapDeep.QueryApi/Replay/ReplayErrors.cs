using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Replay;

public static class ReplayErrors
{
    public static readonly ApiError InvalidSessionId = new("replay.invalid_session_id", "session_id must be 1-200 characters of A-Z, a-z, 0-9, _ or -", "session_id");
    public static readonly ApiError InvalidWindowId = new("replay.invalid_window_id", "window_id must be 1-64 characters of A-Z, a-z, 0-9, _ or -", "window_id");
    public static readonly ApiError InvalidPersonId = new("replay.invalid_person_id", "person_id is invalid", "person_id");
    public static readonly ApiError InvalidCursor = new("replay.invalid_cursor", "cursor is invalid", "cursor");
    public static readonly ApiError InvalidSeq = new("replay.invalid_seq", "seq must be zero or greater", "seq");
    public static readonly ApiError InvalidMaxBytes = new("replay.invalid_max_bytes", "max_bytes is out of range", "max_bytes");
    public static readonly ApiError RecordingNotFound = new("replay.recording_not_found", "Recording not found");
    public static readonly ApiError ChunkNotFound = new("replay.chunk_not_found", "Recording chunk not found");
    public static readonly ApiError StoreUnavailable = new("replay.store_unavailable", "Replay storage is not configured");
}
