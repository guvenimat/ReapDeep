using ReapDeep.Analytics;
using ReapDeep.Analytics.Groups;
using ReapDeep.Analytics.Sql;

namespace ReapDeep.QueryApi.Analytics;

public static class QueryValidation
{
    static SqlBuilder Builder() => new(1, DateTime.UnixEpoch, DateTime.UnixEpoch.AddDays(1));

    public static void ValidateTrendSeries(IReadOnlyList<Series> series)
    {
        Ensure.That(series.Count is > 0 and <= 10, AnalysisErrors.SeriesMustContainItems);
        foreach (var s in series)
        {
            Ensure.That(!string.IsNullOrEmpty(s.Event), AnalysisErrors.SeriesRequiresEvent);
            Ensure.That(s.Metric is null || TrendSql.Metrics.Contains(s.Metric), AnalysisErrors.InvalidMetric(s.Metric, string.Join(" | ", TrendSql.Metrics)));
            if (TrendSql.PropertyMetrics.Contains(s.Metric))
                Ensure.That(!string.IsNullOrWhiteSpace(s.Property), AnalysisErrors.MetricNeedsNumericEventProperty(s.Metric));
            if (s.Metric == "unique_groups")
            {
                Ensure.That(s.GroupType is not null, GroupErrors.TypeRequiredForGroupScope);
                GroupRules.ValidateType(s.GroupType);
            }
            else
                Ensure.That(s.GroupType is null, GroupErrors.TypeOnlyForGroupScope);
        }
    }

    public static (TrendFormula? Formula, string Interval, TimeRange Range, TimeRange? Previous) TrendPlan(TrendRequest req, int seriesCount, TimeZoneInfo tz)
    {
        var formula = string.IsNullOrWhiteSpace(req.Formula) ? null : TrendFormula.Parse(req.Formula, seriesCount);
        var interval = Ensure.OneOf(req.Interval ?? "day", "interval", TimeRange.Intervals);
        var range = TimeRange.Parse(req.DateFrom, req.DateTo, tz, TimeSpan.FromDays(7));
        TimeRange? previous = req.Compare ? TimeRange.Between(range.FromUtc - (range.ToUtc - range.FromUtc), range.FromUtc, tz) : null;
        ValidateFiltersAndBreakdown(req.Filters, req.Breakdown);
        return (formula, interval, range, previous);
    }

    public static void ValidateFunnel(FunnelRequest req, TimeZoneInfo tz)
    {
        var steps = req.Steps ?? [];
        Ensure.That(steps.Count is >= 2 and <= 8, AnalysisErrors.StepsMustContainItems);
        Ensure.That(steps.All(s => !string.IsNullOrEmpty(s.Event)), AnalysisErrors.StepRequiresEvent);
        Ensure.That(steps.Sum(s => s.Filters?.Count ?? 0) <= SqlBuilder.MaxFilters, AnalysisErrors.TooManyStepFilters(SqlBuilder.MaxFilters));
        var window = req.WindowSeconds ?? 7 * 24 * 3600;
        Ensure.That(window is >= 1 and <= 90 * 24 * 3600, AnalysisErrors.WindowOutOfRange);
        var sampling = req.Sampling ?? 1;
        Ensure.That(sampling is >= 0.01 and <= 1, AnalysisErrors.SamplingMustBetween);
        foreach (var step in steps) ValidateFiltersAndBreakdown(step.Filters, null);
        var groupType = GroupQueryRules.GroupType(req.AggregationGroupType, "funnels");
        _ = TimeRange.Parse(req.DateFrom, req.DateTo, tz, TimeSpan.FromDays(30));
        ValidateFiltersAndBreakdown(req.Filters, req.Breakdown, groupType);
    }

    public static void ValidateFiltersAndBreakdown(IEnumerable<Filter>? filters, Breakdown? breakdown, string? extraGroupType = null)
    {
        foreach (var type in GroupQueryRules.Types(filters, breakdown, extraGroupType).Distinct(StringComparer.Ordinal))
            GroupRules.ValidateType(type);
        var nonCohort = filters?.Where(f => f.Scope != "cohort").ToList();
        if (nonCohort is { Count: > 0 })
        {
            var builder = Builder();
            builder.AddFilters(nonCohort);
        }
        if (breakdown is null) return;
        if (breakdown.Scope == "cohort")
        {
            Ensure.That(breakdown.CohortIds is { Count: > 0 }, QueryErrors.CohortFilterNeedsCohortIdProperty("breakdown"));
            return;
        }
        var b = Builder();
        if (breakdown.Scope == "group")
        {
            GroupRules.ValidateType(breakdown.GroupType);
            _ = b.GroupProperty(breakdown.GroupType!, breakdown.Property);
        }
        else
        {
            Ensure.That(breakdown.GroupType is null, GroupErrors.TypeOnlyForGroupScope);
            _ = ColumnMapper.Expression(b, breakdown.Scope, breakdown.Property);
        }
    }
}
