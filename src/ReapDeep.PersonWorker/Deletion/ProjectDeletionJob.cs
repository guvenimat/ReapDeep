using ReapDeep.Replay;

namespace ReapDeep.PersonWorker.Deletion;

public sealed class ProjectDeletionJob(DeletionRepository deletions, StarRocksDeleter? starRocks, IObjectStore? replayStore, ProjectDeletionOptions options,
    ILogger<ProjectDeletionJob> log) : BackgroundService
{
    readonly TimeSpan _interval = options.PollInterval;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (starRocks is null && replayStore is null) return;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                foreach (var p in await deletions.PendingProjectsAsync(options.DelaySeconds, ct)) await RunAsync(p, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Project deletion job failed; retrying in the next run");
            }
            await Task.Delay(_interval, ct);
        }
    }

    async Task RunAsync(DeletionRepository.PendingProjectRecord p, CancellationToken ct)
    {
        var errors = new List<string>();
        if (starRocks is not null)
        {
            try
            {
                await starRocks.DeleteProjectAsync(p.ProjectId, ct);
                log.LogInformation("Project {Project} ({Name}): analytics data deleted", p.ProjectId, p.Name);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                errors.Add(ex.Message);
                log.LogWarning(ex, "Project {Project}: deleting analytics data failed; retrying", p.ProjectId);
            }
        }
        if (replayStore is not null)
        {
            try
            {
                await replayStore.DeletePrefixAsync(ReplayObjectKey.ProjectPrefix(p.ProjectId), ct);
                log.LogInformation("Project {Project} ({Name}): replay data deleted", p.ProjectId, p.Name);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                errors.Add(ex.Message);
                log.LogWarning(ex, "Project {Project}: deleting replay data failed; retrying", p.ProjectId);
            }
        }
        await deletions.CompleteProjectAsync(p.Id, errors.Count == 0 ? null : string.Join("; ", errors), ct);
    }
}
