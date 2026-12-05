using System.Text.Json;
using System.Text.Json.Serialization;
using ReapDeep.Analytics.Cohorts;
using ReapDeep.Analytics.Flags;
using ReapDeep.Analytics.Sql;

namespace ReapDeep.Analytics.Experiments;

public sealed record ExperimentMetric(string? Kind, string? Event = null, List<string>? Steps = null, long? WindowSeconds = null,
    string? Property = null, List<Filter>? Filters = null);

public sealed record ExperimentAnalysis(string? Mode, string? Correction, double? MinimumEffect);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ExperimentMetric))]
[JsonSerializable(typeof(List<ExperimentMetric>))]
[JsonSerializable(typeof(ExperimentAnalysis))]
public partial class ExperimentJsonContext : JsonSerializerContext;

public static class ExperimentStatus
{
    public const string Draft = "draft";
    public const string Running = "running";
    public const string Stopped = "stopped";
}

public static class MetricKinds
{
    public const string Conversion = "conversion";
    public const string Funnel = "funnel";
    public const string Revenue = "revenue";

    public static readonly string[] All = [Conversion, Funnel, Revenue];
}

public static class ExperimentModes
{
    public const string Fixed = "fixed";
    public const string Sequential = "sequential";

    public static readonly string[] All = [Fixed, Sequential];
}

public static class ExperimentCorrections
{
    public const string None = "none";
    public const string Holm = "holm";
    public const string Bh = "bh";

    public static readonly string[] All = [None, Holm, Bh];
}

public static class ExperimentRules
{
    public const int MaxExperimentsPerProject = 200;
    public const int MaxNameLength = 200;
    public const int MaxDescriptionLength = 1000;
    public const int MaxEventLength = 200;
    public const int MinSteps = 2;
    public const int MaxSteps = 8;
    public const long DefaultFunnelWindowSeconds = 7 * 24 * 3600;
    public const long MaxWindowSeconds = 90 * 24 * 3600;
    public const int MaxRangeDays = 366;
    public const int MaxSecondaryMetrics = 3;
    public const double DefaultMinimumEffect = 0.1;
    public const double MinMinimumEffect = 0.01;
    public const double MaxMinimumEffect = 1;

    public static List<ExperimentMetric> SecondaryMetrics(IEnumerable<ExperimentMetric>? metrics)
    {
        var list = (metrics ?? []).ToList();
        Ensure.That(list.Count <= MaxSecondaryMetrics, ExperimentRuleErrors.TooManySecondaryMetrics(MaxSecondaryMetrics));
        return list.Select(m => Metric(m, "secondary metric")).ToList();
    }

    public static ExperimentAnalysis Analysis(ExperimentAnalysis? analysis)
    {
        var mode = string.IsNullOrWhiteSpace(analysis?.Mode) ? ExperimentModes.Fixed : analysis!.Mode.Trim();
        Ensure.That(ExperimentModes.All.Contains(mode), ExperimentRuleErrors.UnknownAnalysisMode(mode));
        var correction = string.IsNullOrWhiteSpace(analysis?.Correction) ? ExperimentCorrections.None : analysis!.Correction.Trim();
        Ensure.That(ExperimentCorrections.All.Contains(correction), ExperimentRuleErrors.UnknownCorrection(correction));
        var minimum = analysis?.MinimumEffect ?? DefaultMinimumEffect;
        Ensure.That(minimum is >= MinMinimumEffect and <= MaxMinimumEffect, ExperimentRuleErrors.MinimumEffectOutOfRange(MinMinimumEffect, MaxMinimumEffect));
        return new ExperimentAnalysis(mode, correction, minimum);
    }

    public static ExperimentMetric Metric(ExperimentMetric? metric, string field = "metric")
    {
        Ensure.That(metric is not null, ExperimentRuleErrors.MetricFieldRequired(field));
        var kind = Ensure.OneOf(metric.Kind, $"{field}.kind", MetricKinds.All);
        var window = metric.WindowSeconds;
        if (window is not null) Ensure.That(window is >= 1 and <= MaxWindowSeconds, ExperimentRuleErrors.MetricWindowOutOfRange(field));
        var filters = CohortRules.NormalizeEventFilters(metric.Filters, ExperimentRuleErrors.MetricFilterScope(field));
        switch (kind)
        {
            case MetricKinds.Funnel:
                var steps = (metric.Steps ?? []).Select(s => Event(s, $"{field}.steps")).ToList();
                Ensure.That(steps.Count is >= MinSteps and <= MaxSteps, ExperimentRuleErrors.StepsMustContainEvents(field, MinSteps, MaxSteps));
                return new ExperimentMetric(kind, Steps: steps, WindowSeconds: window ?? DefaultFunnelWindowSeconds, Filters: filters);
            case MetricKinds.Revenue:
                var property = ColumnMapper.Validate(metric.Property?.Trim() ?? "");
                return new ExperimentMetric(kind, Event(metric.Event, $"{field}.event"), WindowSeconds: window, Property: property, Filters: filters);
            default:
                return new ExperimentMetric(kind, Event(metric.Event, $"{field}.event"), WindowSeconds: window, Filters: filters);
        }
    }

    static string Event(string? name, string field)
    {
        var e = Ensure.NotBlank(name, field, MaxEventLength);
        Ensure.That(e != Sql.ExperimentSql.ExposureEvent, ExperimentRuleErrors.GoalIsExposureEvent(field, Sql.ExperimentSql.ExposureEvent));
        return e;
    }

    public static string Control(string? requested, IReadOnlyList<FlagVariant> variants)
    {
        Ensure.That(variants.Count >= FlagRules.MinVariants, ExperimentRuleErrors.ExperimentNeedsFlagLeastTwoVariants);
        if (string.IsNullOrWhiteSpace(requested)) return variants[0].Key;
        var key = requested.Trim();
        Ensure.That(variants.Any(v => v.Key == key), ExperimentRuleErrors.UnknownControlVariant(key, string.Join(", ", variants.Select(v => v.Key))));
        return key;
    }

    public static (DateTime From, DateTime To) Range(DateTime? start, DateTime? end, DateTime now)
    {
        Ensure.That(start is not null, ExperimentRuleErrors.NotStarted);
        var to = end is { } e && e < now ? e : now;
        Ensure.That(to > start.Value, ExperimentRuleErrors.StartsInFuture);
        Ensure.That(to - start.Value <= TimeSpan.FromDays(MaxRangeDays), ExperimentRuleErrors.RangeTooLong(MaxRangeDays));
        return (start.Value, to);
    }

    public static bool SameVariants(IReadOnlyList<FlagVariant> a, IReadOnlyList<FlagVariant> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Key == p.Second.Key && p.First.Percentage == p.Second.Percentage);

    public static string MetricJson(ExperimentMetric metric) => JsonSerializer.Serialize(metric, ExperimentJsonContext.Default.ExperimentMetric);

    public static ExperimentMetric ParseMetric(string json) =>
        JsonSerializer.Deserialize(json, ExperimentJsonContext.Default.ExperimentMetric) ?? new ExperimentMetric(MetricKinds.Conversion);

    public static string AnalysisJson(ExperimentAnalysis analysis) => JsonSerializer.Serialize(analysis, ExperimentJsonContext.Default.ExperimentAnalysis);

    public static ExperimentAnalysis ParseAnalysis(string json) =>
        Analysis(JsonSerializer.Deserialize(json, ExperimentJsonContext.Default.ExperimentAnalysis) ?? new ExperimentAnalysis(null, null, null));

    public static string MetricsJson(IEnumerable<ExperimentMetric> metrics) =>
        JsonSerializer.Serialize(metrics.ToList(), ExperimentJsonContext.Default.ListExperimentMetric);

    public static List<ExperimentMetric> ParseMetrics(string json) =>
        JsonSerializer.Deserialize(json, ExperimentJsonContext.Default.ListExperimentMetric) ?? [];
}
