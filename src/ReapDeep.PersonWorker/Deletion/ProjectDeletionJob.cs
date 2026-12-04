namespace ReapDeep.PersonWorker.Deletion;

public sealed class ProjectDeletionJob(DeletionRepository deletions, StarRocksDeleter? starRocks, ProjectDeletionOptions options, ILogger<ProjectDeletionJob> log) : BackgroundService
{
    readonly TimeSpan _interval = options.PollInterval;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (starRocks is null) return;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                foreach (var p in await deletions.PendingProjectsAsync(options.DelaySeconds, ct)) await RunAsync(starRocks, p, ct);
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

    async Task RunAsync(StarRocksDeleter deleter, DeletionRepository.PendingProjectRecord p, CancellationToken ct)
    {
        string? error = null;
        try
        {
            await deleter.DeleteProjectAsync(p.ProjectId, ct);
            log.LogInformation("Project {Project} ({Name}): analytics data deleted", p.ProjectId, p.Name);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            error = ex.Message;
            log.LogWarning(ex, "Project {Project}: deleting analytics data failed; retrying", p.ProjectId);
        }
        await deletions.CompleteProjectAsync(p.Id, error, ct);
    }
}
