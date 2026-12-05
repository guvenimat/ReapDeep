using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Destinations;

public static class DestinationErrors
{
    public static readonly ApiError NotFound = new("destination.not_found", "Destination not found");
    public static readonly ApiError TypeRequired = new("destination.type_required", "type is required");
    public static readonly ApiError TypeInvalid = new("destination.type_invalid", "type must be webhook, kafka or s3");
    public static readonly ApiError TypeImmutable = new("destination.type_immutable", "The destination type cannot be changed");
    public static readonly ApiError NameRequired = new("destination.name_required", "name is required");
    public static readonly ApiError EncryptionNotConfigured = new("destination.encryption_not_configured", "Destination secrets are not configured");
    public static readonly ApiError SecretsRequired = new("destination.secrets_required", "Destination secrets are required");
    public static readonly ApiError RotateWebhookOnly = new("destination.rotate_webhook_only", "Only webhook destinations have a signing secret");
    public static readonly ApiError ExportNotS3 = new("destination.export_not_s3", "Only S3 destinations export files");
    public static readonly ApiError ExportDayFuture = new("destination.export_day_future", "Export day cannot be in the future");
    public static readonly ApiError ExportDayInvalid = new("destination.export_day_invalid", "Export day must be yyyy-MM-dd");
    public static readonly ApiError ExportAlreadyRunning = new("destination.export_already_running", "The export for this day is already running");

    public static ApiError TooMany(object? max) => new("destination.too_many", $"A project can have at most {max} destinations");
    public static ApiError EventNameInvalid(object? name) => new("destination.event_name_invalid", $"Invalid event name: {name}");
    public static ApiError TooManyEventNames(object? max) => new("destination.event_names_too_many", $"At most {max} event names can be selected");
    public static ApiError InvalidConfig(object? detail) => new("destination.invalid_config", $"The destination configuration is invalid: {detail}");
    public static ApiError WebhookHttpsRequired = new("destination.webhook_https_required", "webhook_url must use https");
    public static ApiError WebhookPrivateAddress(object? host) => new("destination.webhook_private_address", $"webhook_url resolves to a private or local address: {host}");
    public static ApiError WebhookHostUnresolved(object? host) => new("destination.webhook_host_unresolved", $"webhook_url host does not resolve: {host}");
    public static ApiError KafkaBootstrapRequired = new("destination.kafka_bootstrap_required", "bootstrap_servers is required");
    public static ApiError KafkaTopicRequired = new("destination.kafka_topic_required", "topic is required");
    public static ApiError KafkaProtocolInvalid = new("destination.kafka_protocol_invalid", "security_protocol must be PLAINTEXT, SSL, SASL_PLAINTEXT or SASL_SSL");
    public static ApiError KafkaSaslMechanismInvalid = new("destination.kafka_sasl_mechanism_invalid", "sasl_mechanism must be PLAIN, SCRAM-SHA-256 or SCRAM-SHA-512");
    public static ApiError KafkaSaslCredentialsRequired = new("destination.kafka_sasl_credentials_required", "SASL destinations need a username and password");
    public static ApiError KafkaPrivateAddress(object? host) => new("destination.kafka_private_address", $"The Kafka bootstrap server resolves to a private or local address: {host}");
    public static ApiError S3BucketRequired = new("destination.s3_bucket_required", "bucket is required");
    public static ApiError S3RegionRequired = new("destination.s3_region_required", "region is required");
    public static ApiError S3EndpointInvalid = new("destination.s3_endpoint_invalid", "endpoint must be an absolute http or https URL");
    public static readonly ApiError S3HttpsRequired = new("destination.s3_https_required", "endpoint must use https");
    public static ApiError S3PrivateAddress(object? host) => new("destination.s3_private_address", $"endpoint resolves to a private or local address: {host}");
    public static ApiError S3EndpointUnresolved(object? host) => new("destination.s3_endpoint_unresolved", $"endpoint host does not resolve: {host}");
    public static ApiError S3BackfillRange = new("destination.s3_backfill_range", "backfill_days must be between 0 and 30");
    public static ApiError S3CredentialsRequired = new("destination.s3_credentials_required", "S3 destinations need an access key and a secret key");
}
