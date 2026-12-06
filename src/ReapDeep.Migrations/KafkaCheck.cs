using Confluent.Kafka;
using MySqlConnector;
using ReapDeep.Kafka;

namespace ReapDeep.Migrations;

public static class KafkaCheck
{
    public const string Topic = "kafka_check";
    public const string Database = "reapdeep_kafka_check";
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    static readonly TimeSpan StarRocksTimeout = TimeSpan.FromSeconds(90);

    public static async Task<int> RunAsync(KafkaSettings kafka, KafkaSetupOptions options, string? starRocksAdmin, StarRocksSchemaSettings schema)
    {
        Console.WriteLine($"Kafka: {kafka}");
        var failed = 0;
        async Task<bool> Step(string name, Func<Task<string>> run)
        {
            try
            {
                Console.WriteLine($"  OK   {name}: {await run()}");
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  FAIL {name}: {ex.Message}");
                failed++;
                return false;
            }
        }

        await Step("topics", async () =>
        {
            var created = await KafkaTopics.EnsureAsync(kafka, KafkaTopics.Required(kafka, options.Partitions), options.CreateTopics,
                options.ReplicationFactor, Timeout);
            return created.Count == 0 ? "all present" : $"created {string.Join(", ", created)}";
        });

        var topic = kafka.Topic(Topic);
        var id = Random.Shared.NextInt64(1, long.MaxValue);
        long offset = -1;
        var sent = await Step($"round trip through {topic}", async () =>
        {
            await KafkaTopics.EnsureAsync(kafka, [new TopicSpec(topic, 1, new Dictionary<string, string> { ["retention.ms"] = "3600000" })],
                options.CreateTopics, options.ReplicationFactor, Timeout);
            using var producer = new ProducerBuilder<Null, string>(new ProducerConfig { Acks = Acks.All, MessageTimeoutMs = 15_000 }.Connect(kafka)).Build();
            var delivery = await producer.ProduceAsync(topic, new Message<Null, string> { Value = $"{{\"id\":{id}}}" });
            offset = delivery.Offset.Value;
            using var consumer = new ConsumerBuilder<Ignore, string>(new ConsumerConfig
            {
                GroupId = kafka.ConsumerGroup("kafka-check"),
                EnableAutoCommit = false,
            }.ConnectConsumer(kafka)).Build();
            consumer.Assign(new TopicPartitionOffset(topic, 0, delivery.Offset));
            var deadline = DateTime.UtcNow + Timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (consumer.Consume(TimeSpan.FromSeconds(1)) is { } r && r.Message.Value.Contains(id.ToString()))
                    return $"message read back at offset {offset}";
            }
            throw new TimeoutException("the message was sent but not read back");
        });

        if (sent && !string.IsNullOrWhiteSpace(starRocksAdmin))
        {
            await Step("StarRocks reads the topic", async () =>
            {
                await using var sr = new MySqlConnection(starRocksAdmin);
                await sr.OpenAsync();
                var job = $"probe_{id % 1_000_000_000}";
                try
                {
                    await Exec(sr, $"CREATE DATABASE IF NOT EXISTS {Database}");
                    await Exec(sr, $"CREATE TABLE IF NOT EXISTS {Database}.probe (id BIGINT) DUPLICATE KEY(id) DISTRIBUTED BY HASH(id) BUCKETS 1 PROPERTIES ('replication_num' = '{schema.ReplicationNum}')");
                    await Exec(sr, $"""
                        CREATE ROUTINE LOAD {Database}.{job} ON probe COLUMNS (id)
                        PROPERTIES ("format" = "json", "jsonpaths" = "[\"$.id\"]", "max_batch_interval" = "5")
                        FROM KAFKA (
                        {string.Join(",\n", kafka.RoutineLoadProperties(job).Select(p => $"    {RoutineLoads.Quote(p.Key)} = {RoutineLoads.Quote(p.Value)}"))},
                            "kafka_topic" = {RoutineLoads.Quote(topic)},
                            "kafka_partitions" = "0",
                            "kafka_offsets" = "{offset}"
                        )
                        """);
                    var deadline = DateTime.UtcNow + StarRocksTimeout;
                    while (DateTime.UtcNow < deadline)
                    {
                        await using (var count = new MySqlCommand($"SELECT count(*) FROM {Database}.probe WHERE id = {id}", sr))
                            if (Convert.ToInt64(await count.ExecuteScalarAsync()) > 0) return "a routine load with these settings loaded the message";
                        await using (var state = new MySqlCommand(
                            $"SELECT STATE, REASONS_OF_STATE_CHANGED, OTHER_MSG FROM information_schema.routine_load_jobs WHERE DB_NAME = '{Database}' AND NAME = '{job}'", sr))
                        await using (var reader = await state.ExecuteReaderAsync())
                        {
                            if (await reader.ReadAsync() && reader.GetString(0) is "PAUSED" or "CANCELLED")
                                throw new InvalidOperationException($"the routine load is {reader.GetString(0)}: {(reader.IsDBNull(1) ? "" : reader.GetString(1))} {(reader.IsDBNull(2) ? "" : reader.GetString(2))}".Trim());
                        }
                        await Task.Delay(TimeSpan.FromSeconds(2));
                    }
                    throw new TimeoutException($"StarRocks did not load the message within {StarRocksTimeout.TotalSeconds:0} s");
                }
                finally
                {
                    try { await Exec(sr, $"STOP ROUTINE LOAD FOR {Database}.{job}"); } catch (MySqlException) { }
                    await Exec(sr, $"DROP DATABASE IF EXISTS {Database} FORCE");
                }
            });
        }
        else if (sent)
        {
            Console.WriteLine("  SKIP StarRocks reads the topic: ConnectionStrings__StarRocksAdmin is not set");
        }

        Console.WriteLine(failed == 0 ? "PASSED: Kafka settings work" : $"FAILED: {failed} Kafka check(s) failed");
        return failed == 0 ? 0 : 1;
    }

    static async Task Exec(MySqlConnection sr, string sql)
    {
        await using var cmd = new MySqlCommand(sql, sr);
        await cmd.ExecuteNonQueryAsync();
    }
}

public sealed record KafkaSetupOptions(bool CreateTopics, int Partitions, short ReplicationFactor, bool RecreateRoutineLoads)
{
    public static KafkaSetupOptions From(Func<string, string?> get) => new(
        !bool.TryParse(get("Kafka:CreateTopics"), out var create) || create,
        int.TryParse(get("Kafka:Partitions"), out var partitions) && partitions is >= 1 and <= 1000 ? partitions : KafkaTopics.DefaultPartitions,
        short.TryParse(get("Kafka:ReplicationFactor"), out var rf) && (rf == -1 || rf >= 1) ? rf : (short)-1,
        bool.TryParse(get("Kafka:RecreateRoutineLoads"), out var recreate) && recreate);
}
