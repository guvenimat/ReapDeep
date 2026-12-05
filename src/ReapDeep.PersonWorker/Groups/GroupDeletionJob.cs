using ReapDeep.Analytics.Sql;
using ReapDeep.PersonWorker.Infrastructure;

namespace ReapDeep.PersonWorker.Groups;

public sealed class GroupDeletionJob(GroupRepository groups, StarRocksStore? store, GroupsOptions options, ILogger<GroupDeletionJob> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (store is null)
        {
            log.LogWarning("ConnectionStrings:StarRocks is not set; group deletions will not be processed");
            return;
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                for (var i = 0; i < options.DeletionBatchSize; i++)
                {
                    await using var scope = await groups.ClaimDeletionAsync(ct);
                    if (scope is null) break;
                    await store.ExecuteAsync(GroupSql.Delete(scope.Record.ProjectId, scope.Record.GroupType, scope.Record.GroupKey), ct);
                    await scope.CompleteAsync(ct);
                }
                await groups.PruneDeletionsAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Group deletion failed; retrying in the next run");
            }
            await Task.Delay(TimeSpan.FromSeconds(options.DeletionPollSeconds), ct);
        }
    }
}
