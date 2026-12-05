namespace ReapDeep.PersonWorker.Groups;

public sealed class GroupSyncJob(GroupSyncService sync, GroupsOptions options, ILogger<GroupSyncJob> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!sync.Enabled)
        {
            log.LogWarning("ConnectionStrings:StarRocks is not set; groups will not be synced");
            return;
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await sync.SyncPendingAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Group sync failed; retrying in the next run");
            }
            await Task.Delay(TimeSpan.FromSeconds(options.SyncSeconds), ct);
        }
    }
}
