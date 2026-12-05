using ReapDeep.Ingestion.Replay;
using ReapDeep.Replay;
using ReapDeep.Analytics;

namespace ReapDeep.UnitTests;

public class ReplayIngestionTests
{
    [Fact]
    public void Quota_windows_change_every_minute()
    {
        var now = new DateTime(2026, 12, 5, 12, 0, 15, DateTimeKind.Utc);
        Assert.Equal(ReplayQuota.WindowKey(1, now), ReplayQuota.WindowKey(1, now.AddSeconds(40)));
        Assert.NotEqual(ReplayQuota.WindowKey(1, now), ReplayQuota.WindowKey(1, now.AddSeconds(46)));
        Assert.NotEqual(ReplayQuota.WindowKey(1, now), ReplayQuota.WindowKey(2, now));
    }

    [Fact]
    public void Object_keys_include_the_window_and_padded_sequence()
    {
        Assert.Equal("replay/7/session-1/window-1/00000003", ReplayObjectKey.Chunk(7, "session-1", "window-1", 3));
        Assert.Equal("replay/7/session-1/", ReplayObjectKey.SessionPrefix(7, "session-1"));
        Assert.Equal("replay/7/", ReplayObjectKey.ProjectPrefix(7));
    }

    [Fact]
    public void Disabled_and_unsampled_sessions_are_no_ops()
    {
        Assert.False(ReplaySampling.IsSampled("a", 0));
        Assert.True(ReplaySampling.IsSampled("a", 100));
        Assert.False(ReplaySampling.IsSampled("a", 20));
    }
}

public class ReplayPayloadTests
{
    [Fact]
    public void One_byte_over_the_limit_is_the_catalog_413()
    {
        var value = Convert.ToBase64String(new byte[1_500_001]);
        var error = ReplayPayload.Validate(value, 1_500_000, out _);
        Assert.Equal(ReplayErrors.DataTooLarge, error);
    }

    [Fact]
    public void Invalid_base64_is_a_catalog_400()
    {
        Assert.Equal(ReplayErrors.InvalidData, ReplayPayload.Validate("not base64!", 1_500_000, out _));
    }
}
