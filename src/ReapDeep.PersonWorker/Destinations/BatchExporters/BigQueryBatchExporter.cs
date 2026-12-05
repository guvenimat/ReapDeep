using ReapDeep.Destinations;

namespace ReapDeep.PersonWorker.Destinations;

public sealed class BigQueryBatchExporter(
    DestinationSettingsReader reader,
    DestinationsOptions options,
    WarehousePersonRepository persons) : IBatchExporter
{
    public async Task<BatchExportResult> ExportDayAsync(
        DestinationRepository.DestinationRecord destination,
        DateOnly day,
        IAsyncEnumerable<ExportRow> events,
        CancellationToken ct)
    {
        var config = DestinationConfigParser.ParseBigQuery(reader.Config(destination));
        var secrets = reader.ReadSecrets(destination);
        using var client = new BigQueryRestClient(config, secrets, options.AllowPrivateTargets,
            TimeSpan.FromSeconds(options.WarehouseHttpTimeoutSeconds), options.WarehouseJobPollSeconds,
            options.WarehouseJobTimeoutSeconds);
        await client.RequireDatasetAsync(ct);
        var target = BigQueryTables.EventsDefinition(config);
        var staging = target with { TableId = BigQueryTables.EventsStagingTable(config, destination.Id) };
        await client.EnsureTableAsync(target, ct);
        await client.EnsureTableAsync(staging, ct);

        var directory = Path.Combine(Path.GetTempPath(), "reapdeep-exports");
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $"{destination.Id}-{day:yyyy-MM-dd}-{Guid.CreateVersion7():N}.ndjson");
        try
        {
            var rows = await WarehouseEventFileWriter.WriteAsync(temp, destination.ProjectId, events, gzip: false, ct);
            var bytes = new FileInfo(temp).Length;
            if (rows > 0)
            {
                var job = await client.InsertLoadJobAsync(staging.TableId, temp, staging, ct);
                await client.PollJobAsync(JobId(job), ct);
            }
            await RunQueryAsync(client, BigQuerySqlStore.DeleteEvents(config, target.TableId), BigQuerySqlStore.DeleteEventsParameters(destination.ProjectId, day), ct);
            if (rows > 0)
                await RunQueryAsync(client, BigQuerySqlStore.InsertEvents(config, target.TableId, staging.TableId), [], ct);
            return new BatchExportResult(rows, bytes, $"bigquery:{config.ProjectId}.{config.Dataset}.{target.TableId}");
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (IOException)
            {
            }
        }
    }

    public async Task SyncPersonsAsync(DestinationRepository.DestinationRecord destination, CancellationToken ct)
    {
        var config = DestinationConfigParser.ParseBigQuery(reader.Config(destination));
        var secrets = reader.ReadSecrets(destination);
        using var client = new BigQueryRestClient(config, secrets, options.AllowPrivateTargets,
            TimeSpan.FromSeconds(options.WarehouseHttpTimeoutSeconds), options.WarehouseJobPollSeconds,
            options.WarehouseJobTimeoutSeconds);
        await client.RequireDatasetAsync(ct);
        var target = BigQueryTables.PersonsDefinition(config);
        var staging = target with { TableId = BigQueryTables.PersonsStagingTable(config, destination.Id) };
        await client.EnsureTableAsync(target, ct);
        await client.EnsureTableAsync(staging, ct);

        var directory = Path.Combine(Path.GetTempPath(), "reapdeep-exports");
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $"{destination.Id}-persons-{Guid.CreateVersion7():N}.ndjson");
        try
        {
            var rows = await PersonsFileWriter.WriteAsync(temp, destination.ProjectId, ReadPersonsAsync(destination.ProjectId, ct), gzip: false, ct);
            if (rows > 0)
            {
                var job = await client.InsertLoadJobAsync(staging.TableId, temp, staging, ct);
                await client.PollJobAsync(JobId(job), ct);
            }
            await RunQueryAsync(client, BigQuerySqlStore.DeletePersons(config, target.TableId), [BigQuerySqlStore.Project(destination.ProjectId)], ct);
            if (rows > 0)
                await RunQueryAsync(client, BigQuerySqlStore.InsertPersons(config, target.TableId, staging.TableId), [], ct);
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (IOException)
            {
            }
        }
    }

    static async Task RunQueryAsync(IBigQueryClient client, string sql, IReadOnlyList<BigQueryQueryParameter> parameters, CancellationToken ct)
    {
        var job = await client.InsertQueryJobAsync(sql, parameters, ct);
        await client.PollJobAsync(JobId(job), ct);
    }

    static string JobId(BigQueryJob job) =>
        job.JobReference?.JobId ?? throw new BigQueryException("BigQuery job reference is missing", transient: false);

    async IAsyncEnumerable<WarehousePersonRecord> ReadPersonsAsync(long projectId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var after = Guid.Empty;
        while (true)
        {
            var page = await persons.ReadPageAsync(projectId, after, options.WarehousePersonPageRows, ct);
            if (page.Count == 0) yield break;
            foreach (var row in page) yield return row;
            after = page[^1].Id;
            if (page.Count < options.WarehousePersonPageRows) yield break;
        }
    }
}
