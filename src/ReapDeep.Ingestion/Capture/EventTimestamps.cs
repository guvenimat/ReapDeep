using ReapDeep.Analytics;

namespace ReapDeep.Ingestion.Capture;

public readonly record struct EventTimestamps(DateTime ServerTime, TimeSpan ClockSkew)
{
    public static readonly TimeSpan MaxFuture = TimeSpan.FromHours(1);
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(364);

    public static EventTimestamps For(DateTime serverTime, DateTimeOffset? sentAt) =>
        new(serverTime, sentAt is { } s ? serverTime - s.UtcDateTime : TimeSpan.Zero);

    public static TimeSpan MaxAgeFor(int retentionDays) => TimeSpan.FromDays(Math.Min(MaxAge.TotalDays, retentionDays));

    public DateTime? Resolve(DateTimeOffset? clientTimestamp, int? retentionDays = null)
    {
        var ts = clientTimestamp is { } t ? t.UtcDateTime + ClockSkew : ServerTime;
        if (ts > ServerTime + MaxFuture) return ServerTime;
        return ts < ServerTime - (retentionDays is { } days ? MaxAgeFor(days) : MaxAge) ? null : ts;
    }
}
