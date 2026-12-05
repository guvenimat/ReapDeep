using ReapDeep.Destinations;

namespace ReapDeep.PersonWorker.Destinations;

public sealed class ClickHouseBatchExporter(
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
        var config = DestinationConfigParser.ParseClickHouse(reader.Config(destination));
        var secrets = reader.ReadSecrets(destination);
        using var client = new ClickHouseHttpClient(config, secrets, options.AllowPrivateTargets,
            TimeSpan.FromSeconds(options.WarehouseHttpTimeoutSeconds));
        var staging = ClickHouseSql.EventsStagingTable(config, destination.Id);
        await client.ExecuteAsync(ClickHouseSql.CreateEventsTable(config), null, null, ct);
        await client.ExecuteAsync(ClickHouseSql.CreateStagingTable(config, staging, ClickHouseSql.EventsTable(config)), null, null, ct);
        await client.ExecuteAsync(ClickHouseSql.Truncate(config, staging), null, null, ct);

        var directory = Path.Combine(Path.GetTempPath(), "reapdeep-exports");
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $"{destination.Id}-{day:yyyy-MM-dd}-{Guid.CreateVersion7():N}.ndjson.gz");
        try
        {
            var rows = await WarehouseEventFileWriter.WriteAsync(temp, destination.ProjectId, events, gzip: true, ct);
            var bytes = new FileInfo(temp).Length;
            if (rows > 0)
            {
                await using (var stream = File.OpenRead(temp))
                    await client.ExecuteAsync(ClickHouseSql.InsertJsonEachRow(config, staging), stream, "gzip", ct);
                await client.ExecuteAsync(ClickHouseSql.ReplaceEventsPartition(config, staging, destination.ProjectId, day), null, null, ct);
                await client.DropPartitionAsync(ClickHouseSql.DropStagingEventsPartition(config, staging, destination.ProjectId, day), ct);
            }
            else
            {
                await client.DropPartitionAsync(ClickHouseSql.DropEventsPartition(config, destination.ProjectId, day), ct);
            }
            return new BatchExportResult(rows, bytes, $"clickhouse:{config.Database}.{config.TablePrefix}events");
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
        var config = DestinationConfigParser.ParseClickHouse(reader.Config(destination));
        var secrets = reader.ReadSecrets(destination);
        using var client = new ClickHouseHttpClient(config, secrets, options.AllowPrivateTargets,
            TimeSpan.FromSeconds(options.WarehouseHttpTimeoutSeconds));
        var staging = ClickHouseSql.PersonsStagingTable(config, destination.Id);
        await client.ExecuteAsync(ClickHouseSql.CreatePersonsTable(config), null, null, ct);
        await client.ExecuteAsync(ClickHouseSql.CreateStagingTable(config, staging, ClickHouseSql.PersonsTable(config)), null, null, ct);
        await client.ExecuteAsync(ClickHouseSql.Truncate(config, staging), null, null, ct);

        var directory = Path.Combine(Path.GetTempPath(), "reapdeep-exports");
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $"{destination.Id}-persons-{Guid.CreateVersion7():N}.ndjson.gz");
        try
        {
            var rows = await PersonsFileWriter.WriteAsync(temp, destination.ProjectId, ReadPersonsAsync(destination.ProjectId, ct), gzip: true, ct);
            if (rows > 0)
            {
                await using (var stream = File.OpenRead(temp))
                    await client.ExecuteAsync(ClickHouseSql.InsertJsonEachRow(config, staging), stream, "gzip", ct);
                await client.ExecuteAsync(ClickHouseSql.ReplacePersonsPartition(config, staging, destination.ProjectId), null, null, ct);
                await client.DropPartitionAsync(ClickHouseSql.DropStagingPersonsPartition(config, staging, destination.ProjectId), ct);
            }
            else
            {
                await client.DropPartitionAsync(ClickHouseSql.DropPersonsPartition(config, destination.ProjectId), ct);
            }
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
