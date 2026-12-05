using ReapDeep.Destinations;

namespace ReapDeep.PersonWorker.Destinations;

public sealed record DestinationDeliveryResult(bool Success, bool Retryable, string? Error, TimeSpan? RetryAfter = null);

public interface IDestinationDelivery : IAsyncDisposable
{
    Task<DestinationDeliveryResult> DeliverAsync(IReadOnlyList<DestinationEvent> events, string deliveryId, int attempt, CancellationToken ct);
}

public static class DestinationDeliveryFactory
{
    public static IDestinationDelivery Create(DestinationRepository.DestinationRecord destination, DestinationSettingsReader reader,
        DestinationsOptions options)
    {
        var config = reader.Config(destination);
        var secrets = reader.ReadSecrets(destination);
        return destination.Type switch
        {
            DestinationTypes.Webhook => new WebhookDestinationDelivery(destination.Id, DestinationConfigParser.ParseWebhook(config), secrets, options),
            DestinationTypes.Kafka => new KafkaDestinationDelivery(DestinationConfigParser.ParseKafka(config), secrets),
            _ => throw new InvalidOperationException($"Destination type {destination.Type} is not streamable"),
        };
    }
}

public sealed class WebhookDestinationDelivery : IDestinationDelivery
{
    readonly long _destinationId;
    readonly WebhookConfig _config;
    readonly DestinationSecrets _secrets;
    readonly DestinationsOptions _options;
    readonly WebhookHttpSender _sender;

    public WebhookDestinationDelivery(long destinationId, WebhookConfig config, DestinationSecrets secrets, DestinationsOptions options)
    {
        _destinationId = destinationId;
        _config = config;
        _secrets = secrets;
        _options = options;
        _sender = new WebhookHttpSender(options.AllowPrivateTargets);
    }

    public async Task<DestinationDeliveryResult> DeliverAsync(IReadOnlyList<DestinationEvent> events, string deliveryId, int attempt,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_secrets.WebhookSecret)) return new DestinationDeliveryResult(false, false, "The webhook has no signing secret");
        var uri = WebhookGuard.ParseUrl(_config.Url, requireHttps: !_options.AllowPrivateTargets);
        var payload = DestinationWebhookPayloadBuilder.Build(_destinationId, deliveryId, events);
        var body = DestinationWebhookPayloadBuilder.Serialize(payload);
        var result = await _sender.SendAsync(uri, body, new Dictionary<string, string>
        {
            ["X-ReapDeep-Signature"] = WebhookSignature.Sign(_secrets.WebhookSecret, body),
            ["X-ReapDeep-Delivery"] = deliveryId,
            ["X-ReapDeep-Attempt"] = attempt.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }, _options.WebhookTimeout, ct);
        return new DestinationDeliveryResult(result.Error is null, result.Retryable, result.Error, result.RetryAfter);
    }

    public ValueTask DisposeAsync()
    {
        _sender.Dispose();
        return ValueTask.CompletedTask;
    }
}

public sealed class KafkaDestinationDelivery : IDestinationDelivery
{
    readonly DestinationKafkaProducer _producer;

    public KafkaDestinationDelivery(KafkaConfig config, DestinationSecrets secrets)
    {
        _producer = new DestinationKafkaProducer(config, secrets);
    }

    public async Task<DestinationDeliveryResult> DeliverAsync(IReadOnlyList<DestinationEvent> events, string deliveryId, int attempt,
        CancellationToken ct)
    {
        try
        {
            await _producer.SendBatchAsync(events, ct);
            return new DestinationDeliveryResult(true, false, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new DestinationDeliveryResult(false, DestinationKafkaProducer.IsRetryable(ex), ex.Message);
        }
    }

    public ValueTask DisposeAsync()
    {
        _producer.Dispose();
        return ValueTask.CompletedTask;
    }
}
