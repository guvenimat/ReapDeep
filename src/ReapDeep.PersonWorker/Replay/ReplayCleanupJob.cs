using ReapDeep.PersonWorker.Infrastructure;
using ReapDeep.Replay;

namespace ReapDeep.PersonWorker.Replay;

public sealed class ReplayCleanupJob(ReplayCleanupRepository sessions, IObjectStore? store, ReplayOptions options, ILogger<ReplayCleanupJob> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (store is null)
        {
            log.LogWarning("Replay object store is not configured; replay cleanup is disabled");
            return;
        }
        log.LogInformation("Replay cleanup: every {Interval}, retention {Days} days", TimeSpan.FromSeconds(options.SweepSeconds), options.RetentionDays);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await MarkExpiredAsync(ct);
                await DeleteMarkedAsync(store, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Replay cleanup failed; retrying in the next run");
            }
            await Task.Delay(TimeSpan.FromSeconds(options.SweepSeconds), ct);
        }
    }

    async Task MarkExpiredAsync(CancellationToken ct) =>
        await sessions.MarkExpiredAsync(DateTime.UtcNow.AddDays(-options.RetentionDays), options.CleanupBatchSize, ct);

    async Task DeleteMarkedAsync(IObjectStore store, CancellationToken ct)
    {
        foreach (var session in await sessions.ClaimDeletedAsync(options.CleanupBatchSize, ct))
        {
            await store.DeletePrefixAsync(ReplayObjectKey.SessionPrefix(session.ProjectId, session.SessionId), ct);
            await sessions.DeleteSessionAsync(session.ProjectId, session.SessionId, ct);
        }
    }
}
