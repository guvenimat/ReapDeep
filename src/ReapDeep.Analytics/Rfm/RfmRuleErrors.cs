using ReapDeep.Analytics;

namespace ReapDeep.Analytics.Rfm;

public static class RfmRuleErrors
{
    public static ApiError ScoreOutOfRange(object? r, object? f) =>
        new("rfm.score_out_of_range", $"RFM scores must be 1-5, got R={r} F={f}");
}
