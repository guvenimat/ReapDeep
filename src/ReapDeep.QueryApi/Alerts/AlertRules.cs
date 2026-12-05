using System.Globalization;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Sql;

namespace ReapDeep.QueryApi.Alerts;

public static class AlertRules
{
    public const string Above = "above";
    public const string Below = "below";
    public const string Increase = "increase";
    public const string Decrease = "decrease";
    public static readonly string[] Conditions = [Above, Below, Increase, Decrease];
    public static readonly string[] Windows = ["hour", "day", "week"];

    public const int MaxRootCauseDimensions = 5;
    public static readonly RootCauseDimension[] DefaultRootCauseDimensions =
    [
        new("event", "$device_type"),
        new("event", "$browser"),
        new("event", "$os"),
        new("event", "$referring_domain"),
        new("event", "utm_source"),
        new("event", "utm_medium"),
        new("event", "utm_campaign"),
        new("event", "$country_code"),
    ];

    public const string Pending = "pending";
    public const string Ok = "ok";
    public const string Firing = "firing";
    public const string Error = "error";

    public const string Test = "test";

    public const string Fired = "fired";
    public const string Resolved = "resolved";

    public static ApiError RetryRefusal(string? deliveryStatus) => deliveryStatus switch
    {
        null => AlertErrors.EventNotFound,
        DeliveryPending => AlertErrors.RetryPending,
        DeliveryDelivered => AlertErrors.AlreadyDelivered,
        _ => AlertErrors.NothingToResend,
    };

    public static bool ComparesPeriods(string condition) => condition is Increase or Decrease;

    public static TimeSpan Span(string window) => window switch
    {
        "hour" => TimeSpan.FromHours(1),
        "day" => TimeSpan.FromDays(1),
        _ => TimeSpan.FromDays(7),
    };

    public static TimeSpan CheckEvery(string window, string? metric = null) =>
        metric?.StartsWith("rfm_", StringComparison.Ordinal) == true
            ? TimeSpan.FromHours(24)
            : window switch
            {
                "hour" => TimeSpan.FromMinutes(10),
                "day" => TimeSpan.FromHours(1),
                _ => TimeSpan.FromHours(6),
            };

    public static void Validate(string condition, double threshold)
    {
        Ensure.OneOf(condition, "condition", Conditions);
        Ensure.That(double.IsFinite(threshold), AlertErrors.ThresholdMustNumber);
        if (ComparesPeriods(condition)) Ensure.That(threshold is > 0 and <= 10_000, AlertErrors.ThresholdChangeConditionPercentageBetween);
    }

    public static List<RootCauseDimension> NormalizeRootCauseDimensions(IReadOnlyList<RootCauseDimension>? requested)
    {
        if (requested is null || requested.Count == 0) return [];
        Ensure.That(requested.Count <= MaxRootCauseDimensions, AlertErrors.TooManyRootCauseDimensions(MaxRootCauseDimensions));
        var defaults = DefaultRootCauseDimensions.Select(d => (d.Scope, d.Property)).ToHashSet();
        var result = new List<RootCauseDimension>();
        foreach (var dimension in requested)
        {
            var scope = dimension.Scope;
            Ensure.That(scope is "event" or "person", AlertErrors.RootCauseDimensionScope);
            string property;
            try
            {
                property = ColumnMapper.Validate(dimension.Property);
            }
            catch (ValidationException)
            {
                throw new ValidationException(AlertErrors.RootCauseDimensionProperty(dimension.Property));
            }
            var normalized = new RootCauseDimension(scope, property);
            if (defaults.Contains((scope, property)) || result.Contains(normalized)) continue;
            result.Add(normalized);
        }
        return result;
    }

    public static (bool Firing, string Message) Evaluate(string condition, double threshold, double value, double? previous)
    {
        var v = Format(value);
        switch (condition)
        {
            case Above:
                return (value > threshold, $"{v} is {(value > threshold ? "above" : "not above")} {Format(threshold)}");
            case Below:
                return (value < threshold, $"{v} is {(value < threshold ? "below" : "not below")} {Format(threshold)}");
        }

        var before = previous ?? 0;
        if (before == 0)
        {
            var fired = condition == Increase && value > 0;
            return (fired, $"{v} against 0 in the previous window");
        }
        var change = (value - before) / before * 100;
        var hit = condition == Increase ? change >= threshold : -change >= threshold;
        return (hit, $"{v} is {(change >= 0 ? "+" : "")}{Format(Math.Round(change, 1))}% against {Format(before)} in the previous window (limit {(condition == Increase ? "+" : "-")}{Format(threshold)}%)");
    }

    public const string DeliveryNone = "none";
    public const string DeliveryPending = "pending";
    public const string DeliveryDelivered = "delivered";
    public const string DeliveryFailed = "failed";
    public static readonly TimeSpan[] DefaultRetryDelays =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(3)];

    public static bool Retryable(int? status) => status is null or 408 or 429 or >= 500;

    public static TimeSpan? RetryAfter(int attemptsMade, IReadOnlyList<TimeSpan> delays) =>
        attemptsMade >= 1 && attemptsMade <= delays.Count ? delays[attemptsMade - 1] : null;

    public static IReadOnlyList<TimeSpan> ParseDelays(string? seconds) =>
        string.IsNullOrWhiteSpace(seconds)
            ? DefaultRetryDelays
            : seconds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => TimeSpan.FromSeconds(int.Parse(s, CultureInfo.InvariantCulture))).ToArray();

    public static string? Transition(string state, bool firing) => (state, firing) switch
    {
        (not Firing, true) => Fired,
        (Firing, false) => Resolved,
        _ => null,
    };

    static string Format(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
}
