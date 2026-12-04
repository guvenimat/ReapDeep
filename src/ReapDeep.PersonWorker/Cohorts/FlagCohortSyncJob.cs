using ReapDeep.Analytics.Sql;
using ReapDeep.PersonWorker.Infrastructure;

namespace ReapDeep.PersonWorker.Cohorts;

public sealed class FlagCohortSyncJob(FlagCohortRepository cohorts, StarRocksStore? store, CohortOptions options, ILogger<FlagCohortSyncJob> log) : BackgroundService
{
    public const int MaxMembers = 100_000;
    readonly TimeSpan _interval = options.FlagSyncInterval;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (store is null) return;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var released = await cohorts.ReleaseUnusedAsync(ct);
                if (released > 0) log.LogInformation("Released {Rows} flag cohort members no longer used by an enabled flag", released);
                foreach (var cohort in await cohorts.PendingAsync(ct)) await SyncAsync(store, cohort, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Flag cohort sync failed; retrying in the next run");
            }
            await Task.Delay(_interval, ct);
        }
    }

    async Task SyncAsync(StarRocksStore starRocks, FlagCohortRepository.PendingCohortRecord cohort, CancellationToken ct)
    {
        var ids = await starRocks.QueryAsync(CohortSql.DistinctIds(cohort.ProjectId, cohort.Id, cohort.ActiveVersion, MaxMembers + 1), r => r.GetString(0), ct);
        var tooLarge = ids.Count > MaxMembers;
        await cohorts.ReplaceMembersAsync(cohort, tooLarge ? [] : ids, options.FlagSyncInsertBatch,
            tooLarge ? $"The cohort has more than {MaxMembers} distinct ids; flags treat everyone as outside it" : null, ct);
        if (tooLarge) log.LogWarning("Cohort {Cohort} (project {Project}) is too large for flag targeting", cohort.Id, cohort.ProjectId);
        else log.LogInformation("Cohort {Cohort} (project {Project}): {Ids} distinct ids synced for flag targeting", cohort.Id, cohort.ProjectId, ids.Count);
    }
}
