namespace ReapDeep.Destinations;

public sealed record WebhookConfig(string Url);

public sealed record KafkaConfig(string BootstrapServers, string Topic, string SecurityProtocol, string? SaslMechanism);

public sealed record S3Config(string? Endpoint, string Region, string Bucket, string Prefix, bool ForcePathStyle, int BackfillDays);

public sealed record ClickHouseConfig(string Url, string Database, string TablePrefix, int BackfillDays);

public sealed record BigQueryConfig(string ProjectId, string Dataset, string? Location, string TablePrefix, string? Endpoint, int BackfillDays);

public sealed record DestinationSecrets(
    string? WebhookSecret,
    string? SaslUsername,
    string? SaslPassword,
    string? CaPem,
    string? AccessKey,
    string? SecretKey,
    string? ClickHouseUsername = null,
    string? ClickHousePassword = null,
    string? ServiceAccountJson = null)
{
    public DestinationSecrets Merge(DestinationSecrets patch) => new(
        patch.WebhookSecret ?? WebhookSecret,
        patch.SaslUsername ?? SaslUsername,
        patch.SaslPassword ?? SaslPassword,
        patch.CaPem ?? CaPem,
        patch.AccessKey ?? AccessKey,
        patch.SecretKey ?? SecretKey,
        patch.ClickHouseUsername ?? ClickHouseUsername,
        patch.ClickHousePassword ?? ClickHousePassword,
        patch.ServiceAccountJson ?? ServiceAccountJson);
}

public sealed record DestinationConfigError(string Code, string Message);
