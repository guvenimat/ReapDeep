using MySqlConnector;
using ReapDeep.Destinations;

namespace ReapDeep.PersonWorker.Destinations;

public sealed class DestinationExportJob(
    DestinationRepository repository,
    DestinationSettingsReader reader,
    DestinationExportRepository exports,
    EventFileWriterFactory writers,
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
        foreach (var destination in await repository.ListActiveS3Async(ct))
            foreach (var day in DestinationExportPlanner.DueDays(destination, now, options))
                await repository.PlanExportAsync(destination.Id, day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), ct);

        foreach (var claim in await repository.ClaimExportsAsync(10, now + options.ExportLease, ct))
            await ExportAsync(claim, ct);
    }

    async Task ExportAsync(DestinationRepository.ExportClaim claim, CancellationToken ct)
    {
        var destination = await repository.GetAsync(claim.DestinationId, ct);
        if (destination is null || destination.Type != DestinationTypes.S3 || destination.Status != DestinationStatuses.Active)
        {
            await repository.MarkExportFailedAsync(claim.DestinationId, claim.Day, "The destination is no longer active", null, ct);
            return;
        }

        var day = DateOnly.FromDateTime(claim.Day);
        string? temp = null;
        try
        {
            var config = DestinationConfigParser.ParseS3(reader.Config(destination));
            var secrets = reader.ReadSecrets(destination);
            var writer = writers.Create();
            var directory = Path.Combine(Path.GetTempPath(), "reapdeep-exports");
            Directory.CreateDirectory(directory);
            temp = Path.Combine(directory, $"{destination.Id}-{day:yyyy-MM-dd}-{Guid.CreateVersion7():N}.{writer.Extension}");
            var from = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var to = day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            if (to > DateTime.UtcNow) to = DateTime.UtcNow;
            var rows = await writer.WriteAsync(temp, ReadRowsAsync(destination.ProjectId, from, to, ct), ct);
            var bytes = new FileInfo(temp).Length;
            var key = S3ExportKey.Build(config.Prefix, destination.ProjectId, day, writer.Extension);
            using (var client = new DestinationS3Client(config, secrets, options.AllowPrivateTargets))
                await client.PutFileAsync(key, temp, "application/gzip", ct);
            await repository.MarkExportDoneAsync(destination.Id, claim.Day, rows, bytes, key, ct);
            await repository.RecordExportSucceededAsync(destination.Id, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var now = DateTime.UtcNow;
            var retryable = IsRetryable(ex);
            var next = retryable ? DestinationExportPlanner.NextAttempt(claim.Attempts, now, options) : null;
            var firstFailure = destination.FailingSince ?? now;
            await repository.MarkExportFailedAsync(destination.Id, claim.Day, ex.Message, next, ct);
            if (retryable) await repository.RecordTransientAsync(destination.Id, ex.Message, firstFailure, now, ct);
            if (next is null || now - firstFailure >= TimeSpan.FromMinutes(options.FailurePauseMinutes))
                await repository.SetFailingAsync(destination.Id, ex.Message, now, ct);
            log.LogWarning(ex, "Destination {Destination}: export {Day} failed", destination.Id, day);
        }
        finally
        {
            if (temp is not null)
            {
                try { File.Delete(temp); } catch (IOException) { }
            }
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
        ex is MySqlException or TimeoutException or TaskCanceledException ||
        (ex is HttpRequestException) ||
        (ex is Amazon.S3.AmazonS3Exception s3 && DestinationS3Client.IsRetryable(s3));
}

public sealed class EventFileWriterFactory
{
    public IEventFileWriter Create() => new NdjsonGzipEventFileWriter();
}
