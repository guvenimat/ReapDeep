using MySqlConnector;
using ReapDeep.Destinations;

namespace ReapDeep.PersonWorker.Destinations;

public sealed class DestinationExportJob(
    DestinationRepository repository,
    DestinationExportRepository exports,
    BatchExporterFactory exporters,
    DestinationsOptions options,
    ILogger<DestinationExportJob> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            log.LogInformation("Destination exports are disabled");
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.ExportPollSeconds));
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Destination export job failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    async Task RunOnceAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        foreach (var destination in await repository.ListActiveBatchAsync(ct))
            foreach (var day in DestinationExportPlanner.DueDays(destination, now, options))
                await repository.PlanExportAsync(destination.Id, day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), ct);

        foreach (var claim in await repository.ClaimExportsAsync(10, now + options.ExportLease, ct))
            await ExportAsync(claim, ct);
    }

    async Task ExportAsync(DestinationRepository.ExportClaim claim, CancellationToken ct)
    {
        var destination = await repository.GetAsync(claim.DestinationId, ct);
        if (destination is null || !DestinationTypes.IsBatch(destination.Type) || destination.Status != DestinationStatuses.Active)
        {
            await repository.MarkExportFailedAsync(claim.DestinationId, claim.Day, "The destination is no longer active", null, ct);
            return;
        }

        var day = DateOnly.FromDateTime(claim.Day);
        var now = DateTime.UtcNow;
        try
        {
            var from = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var to = day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            if (to > DateTime.UtcNow) to = DateTime.UtcNow;
            var exporter = exporters.Create(destination);
            var result = await exporter.ExportDayAsync(destination, day, ReadRowsAsync(destination.ProjectId, from, to, ct), ct);
            await repository.MarkExportDoneAsync(destination.Id, claim.Day, result.Rows, result.Bytes, result.Reference, ct);
            if (DestinationTypes.IsWarehouse(destination.Type) &&
                (claim.Manual || DestinationExportPlanner.PersonsSyncDue(destination.PersonsSyncedAt, now, options.WarehousePersonsSyncHours)))
            {
                await exporter.SyncPersonsAsync(destination, ct);
                await repository.MarkPersonsSyncedAsync(destination.Id, DateTime.UtcNow, ct);
            }
            await repository.RecordExportSucceededAsync(destination.Id, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            now = DateTime.UtcNow;
            var retryable = IsRetryable(ex);
            var next = retryable ? DestinationExportPlanner.NextAttempt(claim.Attempts, now, options) : null;
            var firstFailure = destination.FailingSince ?? now;
            await repository.MarkExportFailedAsync(destination.Id, claim.Day, ex.Message, next, ct);
            if (retryable) await repository.RecordTransientAsync(destination.Id, ex.Message, firstFailure, now, ct);
            if (next is null || now - firstFailure >= TimeSpan.FromMinutes(options.FailurePauseMinutes))
                await repository.SetFailingAsync(destination.Id, ex.Message, now, ct);
            log.LogWarning(ex, "Destination {Destination}: export {Day} failed", destination.Id, day);
        }
    }

    async IAsyncEnumerable<ExportRow> ReadRowsAsync(long projectId, DateTime from, DateTime to,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var afterTimestamp = DateTime.UnixEpoch;
        var afterEventId = "";
        while (true)
        {
            var page = await exports.ReadPageAsync(projectId, from, to, afterTimestamp, afterEventId, options.ExportPageRows, ct);
            if (page.Count == 0) yield break;
            foreach (var row in page) yield return row;
            var last = page[^1];
            afterTimestamp = last.Timestamp;
            afterEventId = last.EventId;
            if (page.Count < options.ExportPageRows) yield break;
        }
    }

    static bool IsRetryable(Exception ex) =>
        ex is ClickHouseException { Transient: true } or BigQueryException { Transient: true } ||
        ex is MySqlException or TimeoutException or TaskCanceledException ||
        (ex is HttpRequestException) ||
        (ex is Amazon.S3.AmazonS3Exception s3 && DestinationS3Client.IsRetryable(s3));
}
