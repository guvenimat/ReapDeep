using Confluent.Kafka;
using Confluent.Kafka.Admin;

namespace ReapDeep.Kafka;

public static class KafkaClients
{
    public static T Connect<T>(this T config, KafkaSettings settings) where T : ClientConfig
    {
        foreach (var (key, value) in settings.ClientProperties()) config.Set(key, value);
        return config;
    }

    public static T ConnectConsumer<T>(this T config, KafkaSettings settings) where T : ClientConfig
    {
        config.Connect(settings);
        foreach (var (key, value) in settings.ConsumerProperties()) config.Set(key, value);
        return config;
    }
}

public sealed record TopicSpec(string Name, int Partitions, IReadOnlyDictionary<string, string> Config);

public static class KafkaTopics
{
    public const int DefaultPartitions = 6;
    public const string DeadLetterRetentionMs = "2592000000";

    public static IReadOnlyList<TopicSpec> Required(KafkaSettings settings, int partitions) =>
    [
        new(settings.Topic(KafkaSettings.EventsTopic), partitions, new Dictionary<string, string>()),
        new(settings.Topic(KafkaSettings.PersonUpdatesTopic), partitions, new Dictionary<string, string>()),
        new(settings.Topic(KafkaSettings.PersonDistinctIdUpdatesTopic), partitions, new Dictionary<string, string>()),
        new(settings.Topic(KafkaSettings.DeadLetterTopic), 1, new Dictionary<string, string> { ["retention.ms"] = DeadLetterRetentionMs }),
    ];

    public static IReadOnlyList<TopicSpec> Missing(IEnumerable<TopicSpec> required, IEnumerable<string> existing)
    {
        var have = existing.ToHashSet(StringComparer.Ordinal);
        return [.. required.Where(t => !have.Contains(t.Name))];
    }

    public static async Task<IReadOnlyList<string>> EnsureAsync(KafkaSettings settings, IReadOnlyList<TopicSpec> required, bool create,
        short replicationFactor, TimeSpan timeout)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig().Connect(settings)).Build();
        var metadata = admin.GetMetadata(timeout);
        var missing = Missing(required, metadata.Topics.Where(t => t.Error.Code == ErrorCode.NoError).Select(t => t.Topic));
        if (missing.Count == 0) return [];
        if (!create)
            throw new InvalidOperationException(
                $"Kafka topics are missing: {string.Join(", ", missing.Select(t => t.Name))}. Create them, or set Kafka__CreateTopics=true");
        try
        {
            await admin.CreateTopicsAsync(missing.Select(t => new TopicSpecification
            {
                Name = t.Name,
                NumPartitions = t.Partitions,
                ReplicationFactor = replicationFactor,
                Configs = t.Config.ToDictionary(),
            }));
        }
        catch (CreateTopicsException ex) when (ex.Results.All(r => r.Error.Code is ErrorCode.NoError or ErrorCode.TopicAlreadyExists))
        {
        }
        return [.. missing.Select(t => t.Name)];
    }
}
