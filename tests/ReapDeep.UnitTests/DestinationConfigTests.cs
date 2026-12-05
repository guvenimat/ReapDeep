using System.Text.Json;
using ReapDeep.Destinations;
using ReapDeep.PersonWorker.Destinations;

namespace ReapDeep.UnitTests;

public class DestinationConfigTests
{
    static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Webhook_requires_a_url()
    {
        var config = DestinationConfigParser.ParseWebhook(Json("""{"url":"https://example.com/hook"}"""));
        Assert.Equal("https://example.com/hook", config.Url);
        Assert.Throws<FormatException>(() => DestinationConfigParser.ParseWebhook(Json("""{"url":""}""")));
    }

    [Fact]
    public void Kafka_sasl_defaults_to_plain_and_requires_bootstrap_and_topic()
    {
        var config = DestinationConfigParser.ParseKafka(Json("""
            {"bootstrap_servers":"broker:9092","topic":"events","security_protocol":"sasl_ssl"}
            """));
        Assert.Equal("SASL_SSL", config.SecurityProtocol);
        Assert.Equal("PLAIN", config.SaslMechanism);
        Assert.Throws<FormatException>(() => DestinationConfigParser.ParseKafka(Json("""{"topic":"events"}""")));
    }

    [Fact]
    public void S3_config_normalizes_prefix_and_reads_backfill()
    {
        var config = DestinationConfigParser.ParseS3(Json("""
            {"endpoint":"http://localhost:8333","region":"us-east-1","bucket":"b","prefix":"/reapdeep/","force_path_style":true,"backfill_days":7}
            """));
        Assert.Equal("reapdeep", config.Prefix);
        Assert.True(config.ForcePathStyle);
        Assert.Equal(7, config.BackfillDays);
    }

    [Fact]
    public void ClickHouse_config_defaults_prefix_and_reads_backfill()
    {
        var config = DestinationConfigParser.ParseClickHouse(Json("""
            {"url":"https://clickhouse.example.com:8443","database":"analytics_sink","backfill_days":3}
            """));
        Assert.Equal("reapdeep_", config.TablePrefix);
        Assert.Equal(3, config.BackfillDays);
        Assert.Throws<FormatException>(() => DestinationConfigParser.ParseClickHouse(Json("""{"database":"db"}""")));
    }

    [Fact]
    public void BigQuery_config_reads_optional_location_and_endpoint()
    {
        var config = DestinationConfigParser.ParseBigQuery(Json("""
            {"project_id":"reapdeep-local","dataset":"analytics_sink","location":"EU","endpoint":"http://bigquery-emulator:9050","backfill_days":2}
            """));
        Assert.Equal("reapdeep_", config.TablePrefix);
        Assert.Equal("EU", config.Location);
        Assert.Equal(2, config.BackfillDays);
    }

    [Fact]
    public void Warehouse_secrets_are_read_from_the_same_object()
    {
        var secrets = DestinationConfigParser.ParseSecrets(Json("""
            {"clickhouse_username":"u","clickhouse_password":"p","service_account_json":"{}"}
            """));
        Assert.Equal("u", secrets.ClickHouseUsername);
        Assert.Equal("p", secrets.ClickHousePassword);
        Assert.Equal("{}", secrets.ServiceAccountJson);
    }

    [Fact]
    public void Secrets_are_read_separately_from_config()
    {
        var secrets = DestinationConfigParser.ParseSecrets(Json("""
            {"sasl_username":"u","sasl_password":"p","ca_pem":"pem"}
            """));
        Assert.Equal("u", secrets.SaslUsername);
        Assert.Equal("p", secrets.SaslPassword);
        Assert.Equal("pem", secrets.CaPem);
    }

    [Fact]
    public void Webhook_guard_accepts_only_http_and_https_without_credentials()
    {
        Assert.Equal("https://example.com/hook", WebhookGuard.ParseUrl("https://example.com/hook", true).ToString());
        Assert.Throws<FormatException>(() => WebhookGuard.ParseUrl("http://example.com/hook", true));
        Assert.Throws<FormatException>(() => WebhookGuard.ParseUrl("http://user:pw@example.com/hook", false));
        Assert.Throws<FormatException>(() => WebhookGuard.ParseUrl("ftp://example.com/hook", false));
    }

    [Fact]
    public void Kafka_client_config_maps_sasl_tls_and_ca_pem()
    {
        var config = new KafkaConfig("broker:9093", "events", "SASL_SSL", "SCRAM-SHA-512");
        var secrets = new DestinationSecrets(null, "user", "pw", "-----BEGIN CERTIFICATE-----", null, null);
        var client = DestinationKafkaClient.BuildClientConfig(config, secrets);
        Assert.Equal("broker:9093", client.BootstrapServers);
        Assert.Equal("sasl_ssl", client.Get("security.protocol"));
        Assert.Equal("SCRAM-SHA-512", client.Get("sasl.mechanism"));
        Assert.Equal("user", client.Get("sasl.username"));
        Assert.Equal("pw", client.Get("sasl.password"));
        Assert.Equal("-----BEGIN CERTIFICATE-----", client.Get("ssl.ca.pem"));
        Assert.Equal("false", client.Get("allow.auto.create.topics"));
    }

    [Fact]
    public void Webhook_retry_classification_matches_the_alert_scheme()
    {
        Assert.True(WebhookHttpSender.Retryable(null));
        Assert.True(WebhookHttpSender.Retryable(408));
        Assert.True(WebhookHttpSender.Retryable(429));
        Assert.True(WebhookHttpSender.Retryable(503));
        Assert.False(WebhookHttpSender.Retryable(400));
        Assert.False(WebhookHttpSender.Retryable(410));
    }

    [Fact]
    public void Delivery_id_is_deterministic()
    {
        Assert.Equal("7:2:99", DestinationDeliveryId.Create(7, 2, 99));
    }
}

public class DestinationS3ValidationTests
{
    [Fact]
    public async Task Private_endpoint_is_rejected_unless_private_targets_are_allowed()
    {
        var s3 = new S3Config("https://127.0.0.1:8333", "us-east-1", "bucket", "", true, 0);
        var secrets = new DestinationSecrets(null, null, null, null, "access", "secret");
        var error = await Assert.ThrowsAsync<ReapDeep.Analytics.ValidationException>(() =>
            ReapDeep.QueryApi.Destinations.DestinationService.ValidateS3Async(s3, secrets, allowPrivateTargets: false, CancellationToken.None));
        Assert.Equal("destination.s3_private_address", error.Error.Code);
        await ReapDeep.QueryApi.Destinations.DestinationService.ValidateS3Async(s3, secrets, allowPrivateTargets: true, CancellationToken.None);
    }

public class WarehouseDestinationValidationTests
{
    static DestinationSecrets Secrets(string? user = "u", string? password = "p", string? serviceAccount = null) =>
        new(null, null, null, null, null, null, user, password, serviceAccount);

    [Fact]
    public async Task ClickHouse_requires_https_unless_private_targets_are_allowed()
    {
        var config = new ClickHouseConfig("http://127.0.0.1:8123", "analytics_sink", "reapdeep_", 0);
        var error = await Assert.ThrowsAsync<ReapDeep.Analytics.ValidationException>(() =>
            ReapDeep.QueryApi.Destinations.DestinationService.ValidateClickHouseAsync(config, Secrets(), allowPrivateTargets: false, CancellationToken.None));
        Assert.Equal("destination.invalid_config", error.Error.Code);
        await ReapDeep.QueryApi.Destinations.DestinationService.ValidateClickHouseAsync(config, Secrets(), allowPrivateTargets: true, CancellationToken.None);
    }

    [Fact]
    public async Task ClickHouse_url_rejects_a_path_or_query()
    {
        var config = new ClickHouseConfig("https://example.com/path?x=1", "analytics_sink", "reapdeep_", 0);
        var error = await Assert.ThrowsAsync<ReapDeep.Analytics.ValidationException>(() =>
            ReapDeep.QueryApi.Destinations.DestinationService.ValidateClickHouseAsync(config, Secrets(), allowPrivateTargets: false, CancellationToken.None));
        Assert.Equal("destination.clickhouse_url_invalid", error.Error.Code);
    }

    [Fact]
    public async Task ClickHouse_requires_username_and_password()
    {
        var config = new ClickHouseConfig("https://example.com", "analytics_sink", "reapdeep_", 0);
        var error = await Assert.ThrowsAsync<ReapDeep.Analytics.ValidationException>(() =>
            ReapDeep.QueryApi.Destinations.DestinationService.ValidateClickHouseAsync(config, Secrets(null, null), allowPrivateTargets: false, CancellationToken.None));
        Assert.Equal("destination.clickhouse_credentials_required", error.Error.Code);
    }

    [Fact]
    public async Task BigQuery_requires_a_service_account_without_a_custom_endpoint()
    {
        var config = new BigQueryConfig("reapdeep-local", "analytics_sink", null, "reapdeep_", null, 0);
        var error = await Assert.ThrowsAsync<ReapDeep.Analytics.ValidationException>(() =>
            ReapDeep.QueryApi.Destinations.DestinationService.ValidateBigQueryAsync(config, Secrets(), allowPrivateTargets: false, CancellationToken.None));
        Assert.Equal("destination.bigquery_service_account_required", error.Error.Code);
    }

    [Fact]
    public async Task BigQuery_accepts_a_custom_endpoint_without_a_key()
    {
        var config = new BigQueryConfig("reapdeep-local", "analytics_sink", null, "reapdeep_", "http://127.0.0.1:9050", 0);
        await ReapDeep.QueryApi.Destinations.DestinationService.ValidateBigQueryAsync(config, Secrets(), allowPrivateTargets: true, CancellationToken.None);
    }
}
}
