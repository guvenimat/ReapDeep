using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.Destinations;

namespace ReapDeep.QueryApi.Destinations;

public sealed class DestinationTester(DestinationsOptions options)
{
    public async Task<DestinationTestResponse> TestAsync(long projectId, long destinationId, string type, JsonElement config,
        DestinationSecrets secrets, CancellationToken ct)
    {
        var raw = DestinationTestEvent.Build(projectId);
        var testEvent = DestinationEvent.TryParse(raw) ?? throw new ValidationException(DestinationErrors.InvalidConfig("test event"));
        return type switch
        {
            DestinationTypes.Webhook => await TestWebhookAsync(destinationId, config, secrets, testEvent, ct),
            DestinationTypes.S3 => await TestS3Async(projectId, config, secrets, ct),
            DestinationTypes.ClickHouse => await TestClickHouseAsync(config, secrets, ct),
            DestinationTypes.BigQuery => await TestBigQueryAsync(config, secrets, ct),
            _ => throw new ValidationException(DestinationErrors.TypeInvalid),
        };
    }

    async Task<DestinationTestResponse> TestWebhookAsync(long destinationId, JsonElement config, DestinationSecrets secrets, DestinationEvent testEvent,
        CancellationToken ct)
    {
        var webhook = DestinationConfigParser.ParseWebhook(config);
        Uri uri;
        try
        {
            uri = WebhookGuard.ParseUrl(webhook.Url, requireHttps: !options.AllowPrivateTargets);
        }
        catch (FormatException ex)
        {
            return new DestinationTestResponse(false, null, ex.Message);
        }
        var guard = await WebhookGuard.ResolveAllowedAsync(uri.Host, options.AllowPrivateTargets, ct);
        if (guard.Status != WebhookGuardStatus.Allowed)
            return new DestinationTestResponse(false, null, guard.Error ?? "The webhook target is blocked");
        if (string.IsNullOrWhiteSpace(secrets.WebhookSecret)) return new DestinationTestResponse(false, null, "The webhook has no signing secret");
        var payload = DestinationWebhookPayloadBuilder.Build(destinationId, $"test-{destinationId}", [testEvent]);
        var body = DestinationWebhookPayloadBuilder.Serialize(payload);
        using var sender = new WebhookHttpSender(options.AllowPrivateTargets);
        var result = await sender.SendAsync(uri, body, new Dictionary<string, string>
        {
            ["X-ReapDeep-Signature"] = WebhookSignature.Sign(secrets.WebhookSecret, body),
            ["X-ReapDeep-Delivery"] = $"test-{destinationId}",
            ["X-ReapDeep-Attempt"] = "1",
        }, options.WebhookTimeout, ct);
        return new DestinationTestResponse(result.Error is null, result.Status, result.Error);
    }

    async Task<DestinationTestResponse> TestClickHouseAsync(JsonElement config, DestinationSecrets secrets, CancellationToken ct)
    {
        var clickhouse = DestinationConfigParser.ParseClickHouse(config);
        try
        {
            using var client = new ClickHouseHttpClient(clickhouse, secrets, options.AllowPrivateTargets,
                TimeSpan.FromSeconds(options.WarehouseHttpTimeoutSeconds));
            await client.TestAsync(clickhouse.Database, ct);
            return new DestinationTestResponse(true, null, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new DestinationTestResponse(false, null, ex.Message);
        }
    }

    async Task<DestinationTestResponse> TestBigQueryAsync(JsonElement config, DestinationSecrets secrets, CancellationToken ct)
    {
        var bigQuery = DestinationConfigParser.ParseBigQuery(config);
        try
        {
            using var client = new BigQueryRestClient(bigQuery, secrets, options.AllowPrivateTargets,
                TimeSpan.FromSeconds(options.WarehouseHttpTimeoutSeconds), options.WarehouseJobPollSeconds,
                options.WarehouseJobTimeoutSeconds);
            await client.RequireDatasetAsync(ct);
            return new DestinationTestResponse(true, null, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new DestinationTestResponse(false, null, ex.Message);
        }
    }

    async Task<DestinationTestResponse> TestS3Async(long projectId, JsonElement config, DestinationSecrets secrets, CancellationToken ct)
    {
        var s3 = DestinationConfigParser.ParseS3(config);
        try
        {
            using var client = new DestinationS3Client(s3, secrets, options.AllowPrivateTargets);
            await client.TestAsync(S3ExportKey.TestKey(s3.Prefix, projectId, Guid.CreateVersion7()), ct);
            return new DestinationTestResponse(true, null, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new DestinationTestResponse(false, null, ex.Message);
        }
    }
}
