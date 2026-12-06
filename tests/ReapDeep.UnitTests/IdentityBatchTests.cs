using ReapDeep.PersonWorker.Identity;

namespace ReapDeep.UnitTests;

public class IdentityBatchTests
{
    [Fact]
    public void Consecutive_identity_events_form_one_segment() =>
        Assert.Equal([new IdentitySegment(true, 0, 3)],
            IdentityBatch.Segments([MessageKind.Identity, MessageKind.Identity, MessageKind.Identity]));

    [Fact]
    public void A_group_identify_in_the_middle_splits_the_batch() =>
        Assert.Equal([new IdentitySegment(true, 0, 1), new IdentitySegment(false, 1, 1), new IdentitySegment(true, 2, 1)],
            IdentityBatch.Segments([MessageKind.Identity, MessageKind.Single, MessageKind.Identity]));

    [Fact]
    public void Messages_without_work_do_not_split_a_segment() =>
        Assert.Equal([new IdentitySegment(true, 0, 3)],
            IdentityBatch.Segments([MessageKind.Identity, MessageKind.Ignored, MessageKind.Identity]));

    [Fact]
    public void A_malformed_message_splits_the_batch() =>
        Assert.Equal([new IdentitySegment(true, 0, 2), new IdentitySegment(false, 2, 1), new IdentitySegment(true, 3, 1)],
            IdentityBatch.Segments([MessageKind.Identity, MessageKind.Identity, MessageKind.Single, MessageKind.Identity]));

    [Fact]
    public void An_empty_batch_has_no_segments() =>
        Assert.Empty(IdentityBatch.Segments([]));

    [Fact]
    public void Segments_keep_the_message_order() =>
        Assert.Equal([new IdentitySegment(false, 0, 1), new IdentitySegment(true, 1, 3), new IdentitySegment(false, 4, 1)],
            IdentityBatch.Segments([MessageKind.Single, MessageKind.Identity, MessageKind.Ignored, MessageKind.Identity, MessageKind.Single]));
}
