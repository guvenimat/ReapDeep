using ReapDeep.PersonWorker.Destinations;

namespace ReapDeep.UnitTests;

public class DestinationRetryTests
{
    [Theory]
    [InlineData(1, null, 300, 1)]
    [InlineData(4, null, 300, 8)]
    [InlineData(20, null, 300, 300)]
    [InlineData(1, 30, 300, 30)]
    [InlineData(1, 3600, 300, 300)]
    public void Delay_uses_backoff_retry_after_and_cap(int attempt, int? retryAfterSeconds, int maxSeconds, int expectedSeconds)
    {
        var retryAfter = retryAfterSeconds is { } value ? TimeSpan.FromSeconds(value) : (TimeSpan?)null;
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), DestinationRetry.Delay(attempt, retryAfter, maxSeconds));
    }
}
