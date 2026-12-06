using System.Diagnostics;
using ReapDeep.PersonWorker.Deletion;
using ReapDeep.PersonWorker.Infrastructure;

namespace ReapDeep.PersonWorker.DataRetention;

public sealed class DataRetentionJob(DataRetentionRepository runs, StarRocksDeleter? starRocks, DataRetentionOptions options, ILogger<DataRetentionJob> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (starRocks is null)
        {
            log.LogWarning("ConnectionStrings:StarRocks is not set; data retention is disabled");
            return;
        }
        log.LogInformation("Data retention: every {Interval}, batch {BatchSize}", TimeSpan.FromSeconds(options.IntervalSeconds), options.BatchSize);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                foreach (var project in await runs.DueProjectsAsync(options.BatchSize, ct))
                    await RunAsync(starRocks, project, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Data retention job failed; retrying in the next run");
            }
            await Task.Delay(TimeSpan.FromSeconds(options.IntervalSeconds), ct);
        }
    }

    async Task RunAsync(StarRocksDeleter starRocks, DataRetentionRepository.DueProjectRecord project, CancellationToken ct)
    {
        var floor = DateTime.UtcNow.Date.AddDays(-project.RetentionDays);
        var started = Stopwatch.GetTimestamp();
        try
        {
            await starRocks.DeleteBeforeAsync(project.ProjectId, floor, ct);
            await runs.MarkSucceededAsync(project.ProjectId, floor, ct);
            log.LogInformation("Project {Project}: data before {Floor} deleted in {Elapsed}",
                project.ProjectId, DateOnly.FromDateTime(floor), Stopwatch.GetElapsedTime(started));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Project {Project}: data retention failed; retrying", project.ProjectId);
            await runs.MarkFailedAsync(project.ProjectId, ex.Message, ct);
        }
    }
}
