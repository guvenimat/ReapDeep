using Confluent.Kafka;
using ReapDeep.Kafka;

namespace ReapDeep.PersonWorker.Outbox;

public sealed class OutboxPublisher(OutboxRepository outbox, KafkaSettings kafka, OutboxOptions options, ILogger<OutboxPublisher> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var producer = new ProducerBuilder<string, string>(new ProducerConfig
        {
            Acks = Acks.All,
            EnableIdempotence = true,
            LingerMs = 5,
            MessageTimeoutMs = 10_000,
        }.Connect(kafka))
        .SetErrorHandler((_, e) => log.LogWarning("Kafka: {Reason}", e.Reason))
        .Build();

        var statsAt = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (DateTime.UtcNow - statsAt >= options.StatsInterval)
                {
                    statsAt = DateTime.UtcNow;
                    await MeasureAsync(ct);
                }
                if (await PublishBatchAsync(producer, ct) == 0) await Task.Delay(options.IdleDelay, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Failed to publish outbox, retrying");
                await Task.Delay(options.ErrorDelay, ct);
            }
        }
    }

    async Task MeasureAsync(CancellationToken ct)
    {
        var stats = await outbox.StatsAsync(ct);
        Identity.IdentityMetrics.SetOutbox(stats.Pending, stats.OldestSeconds);
    }

    async Task<int> PublishBatchAsync(IProducer<string, string> producer, CancellationToken ct)
    {
        await using var batch = await outbox.ClaimAsync(options.BatchSize, ct);
        if (batch.Rows.Count == 0) return 0;

        await Task.WhenAll(batch.Rows.Select(r => producer.ProduceAsync(kafka.Topic(r.Topic), new Message<string, string> { Key = r.Key, Value = r.Payload }, ct)));
        await batch.CompleteAsync(ct);
        return batch.Rows.Count;
    }
}
