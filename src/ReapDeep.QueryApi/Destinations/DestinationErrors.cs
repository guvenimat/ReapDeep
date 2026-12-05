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
    public static readonly ApiError ExportNotBatch = new("destination.export_not_batch", "Only batch destinations export files");
    public static readonly ApiError ClickHouseUrlInvalid = new("destination.clickhouse_url_invalid", "url must be an absolute http or https URL");
    public static readonly ApiError ClickHouseDatabaseInvalid = new("destination.clickhouse_database_invalid", "database must be a valid ClickHouse identifier");
    public static readonly ApiError ClickHouseTablePrefixInvalid = new("destination.clickhouse_table_prefix_invalid", "table_prefix must be lowercase letters, digits and underscores, starting with a letter or underscore");
    public static readonly ApiError ClickHouseCredentialsRequired = new("destination.clickhouse_credentials_required", "ClickHouse destinations need a username and password");
    public static readonly ApiError ClickHousePrivateAddress = new("destination.clickhouse_private_address", "url resolves to a private or local address");
    public static readonly ApiError ClickHouseEndpointUnresolved = new("destination.clickhouse_endpoint_unresolved", "url host does not resolve");
    public static readonly ApiError BigQueryProjectInvalid = new("destination.bigquery_project_invalid", "project_id is not a valid BigQuery project id");
    public static readonly ApiError BigQueryDatasetInvalid = new("destination.bigquery_dataset_invalid", "dataset is not a valid BigQuery dataset id");
    public static readonly ApiError BigQueryTablePrefixInvalid = new("destination.bigquery_table_prefix_invalid", "table_prefix must be lowercase letters, digits and underscores, starting with a letter or underscore");
    public static readonly ApiError BigQueryServiceAccountRequired = new("destination.bigquery_service_account_required", "BigQuery destinations need service_account_json unless a custom endpoint is set");
    public static readonly ApiError BigQueryServiceAccountInvalid = new("destination.bigquery_service_account_invalid", "service_account_json is not a valid service account key");
    public static readonly ApiError BigQueryEndpointInvalid = new("destination.bigquery_endpoint_invalid", "endpoint must be an absolute http or https URL");
    public static readonly ApiError BigQueryPrivateAddress = new("destination.bigquery_private_address", "endpoint resolves to a private or local address");
    public static readonly ApiError BigQueryEndpointUnresolved = new("destination.bigquery_endpoint_unresolved", "endpoint host does not resolve");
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
