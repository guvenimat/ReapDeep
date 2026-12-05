using ReapDeep.QueryApi.Replay;

namespace ReapDeep.UnitTests;

public class ReplayBatchTests
{
    static ReplayRepository.ReplayChunkRecord Chunk(int seq, int size) => new(seq, "window", size, 0, 0, "none");

    [Fact]
    public void Extra_row_is_the_next_sequence_when_all_fit()
    {
        var result = ReplayBatch.Select([Chunk(0, 5), Chunk(1, 5), Chunk(2, 5)], 100, 2);
        Assert.Equal([0, 1], result.Selected.Select(chunk => chunk.Seq));
        Assert.Equal(2, result.NextSeq);
    }

    [Fact]
    public void Byte_limit_sets_next_to_the_first_skipped_row()
    {
        var result = ReplayBatch.Select([Chunk(0, 5), Chunk(1, 5), Chunk(2, 5)], 10, 10);
        Assert.Equal([0, 1], result.Selected.Select(chunk => chunk.Seq));
        Assert.Equal(2, result.NextSeq);
    }

    [Fact]
    public void First_chunk_larger_than_max_bytes_is_returned_alone()
    {
        var result = ReplayBatch.Select([Chunk(0, 50), Chunk(1, 5)], 10, 10);
        Assert.Equal([0], result.Selected.Select(chunk => chunk.Seq));
        Assert.Equal(1, result.NextSeq);
    }

    [Fact]
    public void No_extra_row_has_no_next_sequence()
    {
        var result = ReplayBatch.Select([Chunk(0, 5), Chunk(1, 5)], 100, 2);
        Assert.Equal([0, 1], result.Selected.Select(chunk => chunk.Seq));
        Assert.Null(result.NextSeq);
    }
}
