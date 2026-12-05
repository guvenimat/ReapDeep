using System.Text.Json.Serialization;

namespace ReapDeep.Ingestion.Replay;

public sealed record ReplayRequest(
    [property: JsonPropertyName("api_key")] string? ApiKey,
    [property: JsonPropertyName("session_id")] string? SessionId,
    [property: JsonPropertyName("window_id")] string? WindowId,
    [property: JsonPropertyName("distinct_id")] string? DistinctId,
    [property: JsonPropertyName("seq")] int? Seq,
    [property: JsonPropertyName("first_timestamp")] long? FirstTimestamp,
    [property: JsonPropertyName("last_timestamp")] long? LastTimestamp,
    [property: JsonPropertyName("encoding")] string? Encoding,
    [property: JsonPropertyName("data")] string? Data);
