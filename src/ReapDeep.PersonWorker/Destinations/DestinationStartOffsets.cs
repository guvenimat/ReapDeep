using Confluent.Kafka;

namespace ReapDeep.PersonWorker.Destinations;

public static class DestinationStartOffsets
{
    public static readonly TimeSpan Margin = TimeSpan.FromSeconds(5);

    public static DateTime Target(DateTime createdAt)
    {
        var utc = createdAt.Kind switch
        {
            DateTimeKind.Utc => createdAt,
            DateTimeKind.Local => createdAt.ToUniversalTime(),
            _ => DateTime.SpecifyKind(createdAt, DateTimeKind.Utc),
        };
        return utc - Margin;
    }

    public static List<TopicPartition> Uncommitted(IReadOnlyList<TopicPartition> partitions, IReadOnlyDictionary<TopicPartition, Offset> committed) =>
        partitions.Where(p => !committed.TryGetValue(p, out var offset) || offset == Offset.Unset).ToList();
}
