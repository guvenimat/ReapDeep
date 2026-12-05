using ReapDeep.Analytics;
using ReapDeep.QueryApi.Replay;

namespace ReapDeep.UnitTests;

public class ReplayCursorTests
{
    [Fact]
    public void Cursor_round_trips_started_at_and_session_id()
    {
        var value = new ReplayCursor(new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), "session-1").Encode();
        var decoded = ReplayCursor.Decode(value);
        Assert.Equal(new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), decoded.StartedAt);
        Assert.Equal("session-1", decoded.SessionId);
    }

    [Fact]
    public void Invalid_cursor_is_rejected()
    {
        Assert.Throws<ValidationException>(() => ReplayCursor.Decode("not-a-cursor"));
    }
}
