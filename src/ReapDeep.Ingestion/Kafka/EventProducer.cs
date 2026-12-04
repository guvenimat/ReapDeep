using Confluent.Kafka;
using ReapDeep.Kafka;

namespace ReapDeep.Ingestion.Kafka;

public sealed class EventProducer : IDisposable
{
    static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(10);

    readonly IProducer<string, byte[]> _producer;
    readonly string _topic;

    public EventProducer(IConfiguration cfg, KafkaSettings kafka, ILogger<EventProducer> log)
    {
        _topic = cfg["Kafka:Topic"] ?? kafka.Topic(KafkaSettings.EventsTopic);
        _producer = new ProducerBuilder<string, byte[]>(new ProducerConfig
        {
            Acks = Acks.All,
            EnableIdempotence = true,
            LingerMs = 5,
            CompressionType = CompressionType.Lz4,
            MessageTimeoutMs = 10_000,
        }.Connect(kafka))
        .SetErrorHandler((_, e) => log.LogWarning("Kafka: {Reason}", e.Reason))
        .Build();
    }

    public static string Key(long projectId, string distinctId) => $"{projectId}:{distinctId}";

    public Task ProduceAsync(string key, byte[] value) =>
        _producer.ProduceAsync(_topic, new Message<string, byte[]> { Key = key, Value = value });

    public void Flush() => _producer.Flush(FlushTimeout);

    public void Dispose() => _producer.Dispose();

    public static bool IsDeliveryFailure(Exception ex) => ex is ProduceException<string, byte[]> or KafkaException;
}
