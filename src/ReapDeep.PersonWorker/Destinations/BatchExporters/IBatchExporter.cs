namespace ReapDeep.PersonWorker.Destinations;

public sealed record BatchExportResult(long Rows, long Bytes, string Reference);

public interface IBatchExporter
{
    Task<BatchExportResult> ExportDayAsync(
        DestinationRepository.DestinationRecord destination,
        DateOnly day,
        IAsyncEnumerable<ExportRow> events,
        CancellationToken ct);

    Task SyncPersonsAsync(DestinationRepository.DestinationRecord destination, CancellationToken ct);
}
