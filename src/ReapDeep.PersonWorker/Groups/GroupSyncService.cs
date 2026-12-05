using ReapDeep.Analytics.Sql;
using ReapDeep.PersonWorker.Infrastructure;

namespace ReapDeep.PersonWorker.Groups;

public sealed class GroupSyncService(GroupRepository groups, StarRocksStore? store, GroupsOptions options, ILogger<GroupSyncService> log)
{
    public bool Enabled => store is not null;

    public async Task SyncAsync(GroupChange change, CancellationToken ct)
    {
        if (store is null) return;
        try
        {
            await SyncOneAsync(change.ProjectId, change.GroupType, change.GroupKey, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Group {Group} (project {Project}) could not be synced; the sweep retries it",
                change.GroupKey, change.ProjectId);
        }
    }

    public async Task<int> SyncPendingAsync(CancellationToken ct)
    {
        if (store is null) return 0;
        var pending = await groups.PendingSyncAsync(options.SyncBatchSize, ct);
        var synced = 0;
        foreach (var row in pending)
            if (await SyncOneAsync(row.ProjectId, row.GroupType, row.GroupKey, ct)) synced++;
        return synced;
    }

    async Task<bool> SyncOneAsync(long projectId, string groupType, string groupKey, CancellationToken ct)
    {
        await using var scope = await groups.LockForSyncAsync(projectId, groupType, groupKey, ct);
        if (scope is null) return false;
        await store!.ExecuteAsync(GroupSql.Upsert(projectId, groupType, groupKey, scope.Properties, scope.UpdatedAt), ct);
        await scope.MarkSyncedAsync(ct);
        await scope.CommitAsync(ct);
        return true;
    }
}
