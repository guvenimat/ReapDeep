namespace ReapDeep.Destinations;

public static class DestinationTypes
{
    public const string Webhook = "webhook";
    public const string Kafka = "kafka";
    public const string S3 = "s3";
    public const string ClickHouse = "clickhouse";
    public const string BigQuery = "bigquery";

    public static readonly string[] All = [Webhook, Kafka, S3, ClickHouse, BigQuery];
    public static readonly string[] Streaming = [Webhook, Kafka];
    public static readonly string[] Batch = [S3, ClickHouse, BigQuery];
    public static readonly string[] Warehouse = [ClickHouse, BigQuery];

    public static bool IsBatch(string type) => Batch.Contains(type);
    public static bool IsWarehouse(string type) => Warehouse.Contains(type);
}

public static class DestinationStatuses
{
    public const string Active = "active";
    public const string Paused = "paused";
    public const string Failing = "failing";

    public static readonly string[] All = [Active, Paused, Failing];
}

public static class DestinationExportStatuses
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Done = "done";
    public const string Failed = "failed";

    public static readonly string[] All = [Pending, Running, Done, Failed];
}

public static class DestinationTest
{
    public const string EventName = "$destination_test";
    public const string DistinctId = "destination-test";
}
