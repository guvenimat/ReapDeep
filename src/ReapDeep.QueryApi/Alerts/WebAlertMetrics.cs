using ReapDeep.Analytics;
using ReapDeep.QueryApi.Analytics;

namespace ReapDeep.QueryApi.Alerts;

public static class WebAlertMetrics
{
    public const string Visitors = "web:visitors";
    public const string Pageviews = "web:pageviews";
    public const string Sessions = "web:sessions";
    public const string BounceRate = "web:bounce_rate";
    public const string AvgSessionSeconds = "web:avg_session_seconds";
    public const string Default = Visitors;
    public static readonly string[] All = [Visitors, Pageviews, Sessions, BounceRate, AvgSessionSeconds];

    public static string Normalize(string? metric)
    {
        var value = string.IsNullOrWhiteSpace(metric) ? Default : metric.Trim();
        Ensure.That(All.Contains(value, StringComparer.Ordinal), AlertErrors.UnknownWebMetric(value));
        return value;
    }

    public static double Value(string metric, WebSummary summary) => metric switch
    {
        Visitors => summary.Visitors,
        Pageviews => summary.Pageviews,
        Sessions => summary.Sessions,
        BounceRate => summary.BounceRate ?? 0,
        AvgSessionSeconds => summary.AvgSessionSeconds ?? 0,
        _ => throw new ValidationException(AlertErrors.UnknownWebMetric(metric)),
    };
}
