using System.Text.Json;
using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Insights;

public sealed record DashboardDraftInsight(string Name, string Kind, JsonElement Query);
public sealed record DashboardDraftWarning(string Name, string Reason);
public sealed record DashboardDraftResponse(string Name, List<DashboardDraftInsight> Insights, List<DashboardDraftWarning> Warnings,
    string Model, bool Cached);
public sealed record DashboardFromDraftBody(string? Name, string? Description, List<DashboardDraftInsight>? Insights);

public sealed record SavedTrendSeries(string Event, string Metric, string? Property, string? GroupType);
public sealed record SavedTrendQuery(List<SavedTrendSeries> Series, string? Interval, List<Filter> Filters, Breakdown? Breakdown,
    bool Deduplicate, string Chart, string? Formula, bool Compare);
public sealed record SavedFunnelQuery(List<string> Steps, List<List<Filter>>? StepFilters, long WindowSeconds, List<Filter> Filters,
    Breakdown? Breakdown, double Sampling, string? AggregationGroupType);
public sealed record SavedRetentionQuery(string StartEvent, string ReturnEvent, string Period, int Periods, List<Filter> Filters);
