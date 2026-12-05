using ReapDeep.Destinations;

namespace ReapDeep.PersonWorker.Destinations;

public sealed class BatchExporterFactory(
    DestinationSettingsReader reader,
    DestinationsOptions options,
    WarehousePersonRepository persons)
{
    public IBatchExporter Create(DestinationRepository.DestinationRecord destination) =>
        destination.Type switch
        {
            DestinationTypes.S3 => new S3BatchExporter(reader, options),
            DestinationTypes.ClickHouse => new ClickHouseBatchExporter(reader, options, persons),
            DestinationTypes.BigQuery => new BigQueryBatchExporter(reader, options, persons),
            _ => throw new InvalidOperationException($"Destination type {destination.Type} is not a batch export"),
        };
}
