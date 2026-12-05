using Confluent.Kafka;
using ReapDeep.Destinations;

namespace ReapDeep.PersonWorker.Destinations;

public static class DestinationKafkaClient
{
    public static ProducerConfig BuildClientConfig(KafkaConfig config, DestinationSecrets secrets, int messageTimeoutMs = 30_000)
    {
        var client = new ProducerConfig
        {
            BootstrapServers = config.BootstrapServers,
            MessageTimeoutMs = messageTimeoutMs,
            RequestTimeoutMs = messageTimeoutMs,
            EnableIdempotence = true,
            Acks = Acks.All,
            LingerMs = 0,
        };
        client.Set("security.protocol", config.SecurityProtocol.ToLowerInvariant());
        client.Set("allow.auto.create.topics", "false");
        if (config.SecurityProtocol is "SASL_PLAINTEXT" or "SASL_SSL")
        {
            client.Set("sasl.mechanism", config.SaslMechanism ?? "PLAIN");
            client.Set("sasl.username", secrets.SaslUsername ?? "");
            client.Set("sasl.password", secrets.SaslPassword ?? "");
        }
        if (config.SecurityProtocol is "SSL" or "SASL_SSL")
        {
            client.Set("ssl.endpoint.identification.algorithm", "https");
            if (!string.IsNullOrWhiteSpace(secrets.CaPem)) client.Set("ssl.ca.pem", secrets.CaPem);
        }
        return client;
    }

    public static IProducer<string, byte[]> CreateProducer(KafkaConfig config, DestinationSecrets secrets) =>
        new ProducerBuilder<string, byte[]>(BuildClientConfig(config, secrets)).Build();
}

public sealed class DestinationKafkaProducer : IDisposable
{
    readonly IProducer<string, byte[]> _producer;
    readonly string _topic;

    public DestinationKafkaProducer(KafkaConfig config, DestinationSecrets secrets)
    {
        _topic = config.Topic;
        _producer = DestinationKafkaClient.CreateProducer(config, secrets);
    }

    public async Task SendBatchAsync(IReadOnlyList<DestinationEvent> events, CancellationToken ct)
    {
        foreach (var e in events)
            await _producer.ProduceAsync(_topic, new Message<string, byte[]> { Key = e.DistinctId, Value = e.Raw }, ct);
        if (_producer.Flush(TimeSpan.FromSeconds(30)) > 0)
            throw new KafkaException(new Error(ErrorCode.Local_TimedOut, "The customer Kafka topic did not acknowledge every event"));
    }

    public async Task SendTestAsync(DestinationEvent e, CancellationToken ct)
    {
        await _producer.ProduceAsync(_topic, new Message<string, byte[]> { Key = e.DistinctId, Value = e.Raw }, ct);
        if (_producer.Flush(TimeSpan.FromSeconds(30)) > 0)
            throw new KafkaException(new Error(ErrorCode.Local_TimedOut, "The customer Kafka topic did not acknowledge the test event"));
    }

    public static bool IsRetryable(Exception ex) =>
        ex switch
        {
            ProduceException<string, byte[]> produce => IsRetryable(produce.Error.Code),
            KafkaException kafka => IsRetryable(kafka.Error.Code),
            TimeoutException => true,
            _ => false,
        };

    static bool IsRetryable(ErrorCode code) => code is ErrorCode.Local_TimedOut or ErrorCode.Local_Transport or
        ErrorCode.Local_AllBrokersDown or ErrorCode.RequestTimedOut or ErrorCode.NotEnoughReplicas or
        ErrorCode.NotEnoughReplicasAfterAppend or ErrorCode.BrokerNotAvailable or ErrorCode.LeaderNotAvailable or
        ErrorCode.NetworkException;

    public void Dispose()
    {
        _producer.Flush(TimeSpan.FromSeconds(5));
        _producer.Dispose();
    }
}
