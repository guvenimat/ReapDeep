using ReapDeep.Analytics;

namespace ReapDeep.Ingestion.Replay;

public static class ReplayErrors
{
    public static readonly ApiError ApiKeyRequired = new("ingestion.api_key_required", "api_key is required", "api_key");

    public static readonly ApiError InvalidSessionId = new("ingestion.replay_invalid_session_id", "session_id must be 1-200 characters of A-Z, a-z, 0-9, _ or -", "session_id");

    public static readonly ApiError InvalidWindowId = new("ingestion.replay_invalid_window_id", "window_id must be 1-64 characters of A-Z, a-z, 0-9, _ or -", "window_id");

    public static readonly ApiError InvalidDistinctId = new("ingestion.replay_invalid_distinct_id", "distinct_id is required (at most 200 bytes)", "distinct_id");

    public static readonly ApiError InvalidSeq = new("ingestion.replay_invalid_seq", "seq must be zero or greater", "seq");

    public static readonly ApiError InvalidTimestamps = new("ingestion.replay_invalid_timestamps", "first_timestamp must not exceed last_timestamp and both must be recent", "first_timestamp");

    public static readonly ApiError InvalidEncoding = new("ingestion.replay_invalid_encoding", "encoding must be gzip or none", "encoding");

    public static readonly ApiError DataRequired = new("ingestion.replay_data_required", "data is required", "data");

    public static readonly ApiError InvalidData = new("ingestion.replay_invalid_data", "data must be base64", "data");

    public static readonly ApiError DataTooLarge = new("ingestion.replay_data_too_large", "data is larger than the replay limit", "data");

    public static readonly ApiError RateLimited = new("ingestion.replay_rate_limited", "This project is over its replay chunk limit for this minute");

    public static readonly ApiError StoreUnavailable = new("ingestion.replay_store_unavailable", "Replay storage is not configured or unavailable");

    public static readonly ApiError StoreFailed = new("ingestion.replay_store_failed", "Replay storage failed");
}
