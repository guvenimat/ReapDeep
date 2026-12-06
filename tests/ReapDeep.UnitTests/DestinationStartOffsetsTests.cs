using Confluent.Kafka;
using ReapDeep.PersonWorker.Destinations;

namespace ReapDeep.UnitTests;

public class DestinationStartOffsetsTests
{
    [Fact]
    public void Target_subtracts_the_margin_from_utc_creation_time()
    {
        var created = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
        var target = DestinationStartOffsets.Target(created);
        Assert.Equal(created.AddSeconds(-5), target);
        Assert.Equal(DateTimeKind.Utc, target.Kind);
    }

    [Fact]
    public void Target_converts_local_creation_time_to_utc()
    {
        var created = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Local);
        var target = DestinationStartOffsets.Target(created);
        Assert.Equal(created.ToUniversalTime().AddSeconds(-5), target);
        Assert.Equal(DateTimeKind.Utc, target.Kind);
    }

    [Fact]
    public void Uncommitted_lists_partitions_without_a_committed_offset()
    {
        var partitions = new List<TopicPartition> { new("events", 0), new("events", 1), new("events", 2), new("events", 3) };
        var committed = new Dictionary<TopicPartition, Offset>
        {
            [new TopicPartition("events", 0)] = 42,
            [new TopicPartition("events", 1)] = Offset.Unset,
            [new TopicPartition("events", 3)] = Offset.End,
        };
        var uncommitted = DestinationStartOffsets.Uncommitted(partitions, committed);
        Assert.Equal(new[] { new TopicPartition("events", 1), new TopicPartition("events", 2) }, uncommitted);
    }

    [Fact]
    public void Uncommitted_is_empty_when_every_partition_has_an_offset()
    {
        var partitions = new List<TopicPartition> { new("events", 0), new("events", 1) };
        var committed = new Dictionary<TopicPartition, Offset>
        {
            [new TopicPartition("events", 0)] = 0,
            [new TopicPartition("events", 1)] = 7,
        };
        Assert.Empty(DestinationStartOffsets.Uncommitted(partitions, committed));
    }
}
