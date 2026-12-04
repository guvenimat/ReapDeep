using Confluent.Kafka;
using Dapper;
using Npgsql;
using ReapDeep.Kafka;

namespace ReapDeep.PersonWorker.Outbox;

public sealed class OutboxPublisher(NpgsqlDataSource db, KafkaSettings kafka, OutboxOptions options, ILogger<OutboxPublisher> log) : BackgroundService
{
    internal sealed record OutboxRecord(long Id, string Topic, string Key, string Payload);

    internal sealed record OutboxStatsRecord(long Pending, double OldestSeconds);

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
        await using var conn = await db.OpenConnectionAsync(ct);
        var stats = await conn.QuerySingleAsync<OutboxStatsRecord>(
            "SELECT count(*) AS pending, COALESCE(extract(epoch FROM now() - min(created_at)), 0)::float8 AS oldest_seconds FROM person_outbox");
        Identity.IdentityMetrics.SetOutbox(stats.Pending, stats.OldestSeconds);
    }

    async Task<int> PublishBatchAsync(IProducer<string, string> producer, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        var rows = (await conn.QueryAsync<OutboxRecord>(
            "SELECT id, topic, key, payload::text AS payload FROM person_outbox ORDER BY id LIMIT @Limit FOR UPDATE SKIP LOCKED",
            new { Limit = options.BatchSize }, tx)).AsList();
        if (rows.Count == 0) return 0;

        await Task.WhenAll(rows.Select(r => producer.ProduceAsync(kafka.Topic(r.Topic), new Message<string, string> { Key = r.Key, Value = r.Payload }, ct)));
        await conn.ExecuteAsync("DELETE FROM person_outbox WHERE id = ANY(@Ids)", new { Ids = rows.Select(r => r.Id).ToArray() }, tx);
        await tx.CommitAsync(ct);
        return rows.Count;
    }
}
