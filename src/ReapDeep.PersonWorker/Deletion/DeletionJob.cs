namespace ReapDeep.PersonWorker.Deletion;

public sealed class DeletionJob(DeletionRepository deletions, StarRocksDeleter? starRocks, DeletionOptions options, ILogger<DeletionJob> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (starRocks is null)
        {
            log.LogWarning("ConnectionStrings:StarRocks is not set; deletion requests will not be processed");
            return;
        }
        log.LogInformation("Deletion job: every {Interval}, requests older than {MinAge}", options.Interval, options.MinAge);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                while (await ProcessBatchAsync(starRocks, ct) == options.BatchSize)
                {
                }
                await starRocks.PurgeTombstonesAsync(DateTime.UtcNow - options.TombstoneDelay, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Deletion job failed; retrying in the next run");
            }
            await Task.Delay(options.Interval, ct);
        }
    }

    async Task<int> ProcessBatchAsync(StarRocksDeleter starRocks, CancellationToken ct)
    {
        await using var scope = await deletions.BeginAsync(ct);
        var requests = await scope.ClaimAsync(DateTime.UtcNow - options.MinAge, options.BatchSize);
        if (requests.Count == 0) return 0;

        var eventDistinctIds = 0;
        var mappings = 0;
        var persons = 0;
        var staticMembers = 0;
        foreach (var project in requests.GroupBy(r => r.ProjectId))
        {
            var batch = await scope.ProjectAsync(project.Key, project.ToList());
            await batch.ResolveAndLockAsync();
            await starRocks.DeleteEventsAsync(project.Key, batch.DistinctIds, ct);
            await starRocks.DeleteCohortMembershipsAsync(project.Key, batch.DistinctIds, ct);
            var result = await batch.ApplyAsync();
            eventDistinctIds += batch.DistinctIds.Count;
            mappings += result.DistinctIds;
            persons += result.Persons;
            staticMembers += result.StaticCohortMembers;
        }

        await scope.MarkProcessedAsync([.. requests.Select(r => r.Id)]);
        await scope.CommitAsync(ct);

        log.LogInformation("Processed {Requests} deletion requests: events and cohort memberships of {EventDistinctIds} distinct_ids, {DistinctIds} distinct_id mappings, {Persons} persons and {StaticMembers} static cohort members deleted",
            requests.Count, eventDistinctIds, mappings, persons, staticMembers);
        return requests.Count;
    }
}
