using ReapDeep.Ingestion.Infrastructure;

namespace ReapDeep.Ingestion.Capture;

public sealed class IdempotencyCleanup(IdempotencyRepository requests, IngestionOptions options, ILogger<IdempotencyCleanup> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var removed = await requests.PurgeAsync(options.IdempotencyRetention, ct);
                if (removed > 0) log.LogInformation("Removed {Count} idempotency keys older than {Days} days", removed, options.IdempotencyDays);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(ex, "Removing old idempotency keys failed; retrying later");
            }
            await Task.Delay(options.IdempotencyCleanupInterval, ct);
        }
    }
}
