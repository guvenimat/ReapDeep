using System.Diagnostics;
using ReapDeep.Analytics.Privacy;

namespace ReapDeep.UnitTests;

public class SensitiveDataLengthTests
{
    [Fact]
    public void Values_longer_than_the_limit_are_rejected_before_any_pattern()
    {
        var value = new string('a', 100_000) + "@example.com";
        var started = Stopwatch.GetTimestamp();

        Assert.Null(SensitiveDataRules.Classify(value));
        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromMilliseconds(100));
    }
}
