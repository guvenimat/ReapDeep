using ReapDeep.Destinations;

namespace ReapDeep.PersonWorker.Destinations;

public sealed class S3BatchExporter(DestinationSettingsReader reader, DestinationsOptions options) : IBatchExporter
{
    public async Task<BatchExportResult> ExportDayAsync(
        DestinationRepository.DestinationRecord destination,
        DateOnly day,
        IAsyncEnumerable<ExportRow> events,
        CancellationToken ct)
    {
        var config = DestinationConfigParser.ParseS3(reader.Config(destination));
        var secrets = reader.ReadSecrets(destination);
        var writer = new NdjsonGzipEventFileWriter();
        var directory = Path.Combine(Path.GetTempPath(), "reapdeep-exports");
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $"{destination.Id}-{day:yyyy-MM-dd}-{Guid.CreateVersion7():N}.{writer.Extension}");
        try
        {
            var rows = await writer.WriteAsync(temp, events, ct);
            var bytes = new FileInfo(temp).Length;
            var key = S3ExportKey.Build(config.Prefix, destination.ProjectId, day, writer.Extension);
            using var client = new DestinationS3Client(config, secrets, options.AllowPrivateTargets);
            await client.PutFileAsync(key, temp, "application/gzip", ct);
            return new BatchExportResult(rows, bytes, key);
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

    public Task SyncPersonsAsync(DestinationRepository.DestinationRecord destination, CancellationToken ct) => Task.CompletedTask;
}
