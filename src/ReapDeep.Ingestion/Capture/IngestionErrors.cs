using ReapDeep.Analytics;

namespace ReapDeep.Ingestion.Capture;

public static class IngestionErrors
{
    public static readonly ApiError NotLoaded = new("ingestion.not_loaded", "project keys are not loaded");

    public static readonly ApiError InvalidJson = new("ingestion.invalid_json", "Invalid JSON");

    public static readonly ApiError ApiKeyAndBatchRequired = new("ingestion.api_key_and_batch_required", "api_key and batch are required");

    public static readonly ApiError BatchRequired = new("ingestion.batch_required", "batch is required", "batch");

    public static ApiError BatchTooLarge(int max) => new("ingestion.batch_too_large", $"batch can contain at most {max} events", "batch");

    public static readonly ApiError ServerKeyFromBrowser = new("ingestion.server_key_from_browser", "Server keys must stay on the server; this request came from a browser");

    public static readonly ApiError ServerKeyRequired = new("ingestion.server_key_required", "A server key is required: Authorization: Bearer sk_...");

    public static readonly ApiError QuotaExceeded = new("ingestion.quota_exceeded", "This project is over its ingestion quota for this second");

    public static readonly ApiError InvalidIdempotencyKey = new("ingestion.invalid_idempotency_key",
        $"Idempotency-Key must be 1-{IdempotencyKey.MaxLength} visible ASCII characters", IdempotencyKey.Header);

    public static readonly ApiError RequestInProgress = new("ingestion.request_in_progress",
        "A request with this Idempotency-Key is still being processed; retry in a moment", IdempotencyKey.Header);

    public static readonly ApiError WrongRegion = new("ingestion.wrong_region",
        "This project's data is in another region; send events to the ingest_url in this response");
}
