using ReapDeep.Analytics;

namespace ReapDeep.UnitTests;

public class ReplaySamplingTests
{
    [Theory]
    [InlineData("a", 3826002220u)]
    [InlineData("b", 3876335077u)]
    [InlineData("session-1", 1936347597u)]
    [InlineData("İstanbul", 2478284176u)]
    public void Hash_uses_the_shared_fnv_vectors(string sessionId, uint expected) =>
        Assert.Equal(expected, ReplaySampling.Hash(sessionId));

    [Fact]
    public void Sampling_uses_hash_modulo_100()
    {
        Assert.True(ReplaySampling.IsSampled("a", 21));
        Assert.False(ReplaySampling.IsSampled("a", 20));
        Assert.True(ReplaySampling.IsSampled("a", 100));
        Assert.False(ReplaySampling.IsSampled("a", 0));
    }
}
