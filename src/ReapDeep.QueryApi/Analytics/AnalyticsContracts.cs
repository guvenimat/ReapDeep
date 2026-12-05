using System.Text.Json;
using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Analytics;

public sealed record TrendRequest(
    List<Series>? Series, string? DateFrom, string? DateTo, string? Interval,
    List<Filter>? Filters, Breakdown? Breakdown, bool Deduplicate, bool Explain, string? Formula = null, bool Compare = false);
public sealed record TrendPoint(string Bucket, double Count);
public sealed record TrendResult(
    string Event, string Metric, string? BreakdownValue, double Total, List<TrendPoint> Data,
    string? Property = null, string? Compare = null, string? Series = null);
public sealed record TrendResponse(string Interval, string Timezone, List<TrendResult> Results, double TookMs);

public sealed record FunnelRequest(
    List<FunnelStep>? Steps, string? DateFrom, string? DateTo, long? WindowSeconds,
    List<Filter>? Filters, Breakdown? Breakdown, double? Sampling, bool Explain, string? AggregationGroupType = null);
public sealed record FunnelStepResult(int Step, string Event, long Count, double ConversionFromFirst, double ConversionFromPrevious);
public sealed record FunnelResult(string? BreakdownValue, List<FunnelStepResult> Steps);
public sealed record FunnelStepTime(int Step, long Persons, double? AvgSeconds, double? MedianSeconds);
public sealed record FunnelTimes(List<FunnelStepTime> Steps, double? AvgSeconds, double? MedianSeconds);
public sealed record FunnelResponse(long WindowSeconds, double Sampling, List<FunnelResult> Results, double TookMs, FunnelTimes? Times = null);
public sealed record FunnelPersonsRequest(
    List<FunnelStep>? Steps, string? DateFrom, string? DateTo, long? WindowSeconds, List<Filter>? Filters, int? Step, string? Kind, int? Limit,
    string? AggregationGroupType = null);
public sealed record FunnelPersonsResponse(int Step, string Kind, long Total, List<ReapDeep.QueryApi.Cohorts.CohortPerson> Persons, double TookMs);

public sealed record RetentionRequest(
    string? StartEvent, string? ReturnEvent, string? Period, int? Periods, string? DateFrom, string? DateTo,
    List<Filter>? Filters, bool Explain, string? StartAction = null, string? ReturnAction = null);
public sealed record RetentionCohort(string CohortStart, long Size, List<long?> Counts);
public sealed record RetentionResponse(string Period, int Periods, string Timezone, List<RetentionCohort> Cohorts, List<double?> Average, double TookMs);

public sealed record PathsRequest(
    string? StartEvent, int? Depth, int? WindowSeconds, bool? PageviewPaths, string? DateFrom, string? DateTo,
    List<Filter>? Filters, bool Explain, string? StartAction = null);
public sealed record PathNode(string Name, long Persons);
public sealed record PathStep(int Step, long Persons, List<PathNode> Nodes);
public sealed record PathSequence(List<string> Nodes, long Persons);
public sealed record PathsResponse(string StartEvent, int Depth, long Persons, List<PathStep> Steps, List<PathSequence> Paths, double TookMs);

public sealed record EventsQuery(string? Event, string? DistinctId, string? PersonId, string? DateFrom, string? DateTo, int? Limit);
public sealed record EventRow(
    string EventId, string Event, DateTime Timestamp, string DistinctId, string ResolvedPersonId,
    Dictionary<string, string> Columns, JsonElement? Properties);
public sealed record EventsResponse(List<EventRow> Events, double TookMs);

public sealed record RfmRequest(int? WindowDays, string? PurchaseEvent, string? AmountProperty, List<Filter>? Filters, bool Explain);
public sealed record RfmCacheKey(RfmRequest Request, string? Currency);
public sealed record RfmCell(int R, int F, long Persons, string Segment);
public sealed record RfmSegmentResult(
    string Key, string Name, string Description, long Persons, double Share,
    double? AvgRecencyDays, double? AvgFrequency, double? AvgMonetary, double Revenue, double RevenueShare);
public sealed record RfmScoreRange(int Score, long? Min, long? Max);
public sealed record RfmThresholds(List<RfmScoreRange> Recency, List<RfmScoreRange> Frequency);
public sealed record RfmResponse(
    int WindowDays, string PurchaseEvent, string AmountProperty, DateTime CalculatedAt, long Customers, double Revenue,
    string? BaseCurrency, List<string> Currencies, List<string> UnconvertedCurrencies, List<RfmCell> Grid,
    List<RfmSegmentResult> Segments, RfmThresholds Thresholds, double TookMs);

public sealed record RfmMigrationRequest(int? WindowDays, string? PurchaseEvent, int? PeriodDays);
public sealed record RfmMigrationRow(string From, string To, long Persons);
public sealed record RfmMigrationResponse(int WindowDays, int PeriodDays, DateTime FromDate, DateTime ToDate, List<RfmMigrationRow> Rows, double TookMs);
public sealed record RfmPersonResponse(int WindowDays, string? Segment, string? SegmentName, int? R, int? F, long? RecencyDays, long? Orders, double? Monetary,
    string? BaseCurrency);

public sealed record LifecycleRequest(
    string? Event, string? Period, int? LookbackDays, string? DateFrom, string? DateTo, List<Filter>? Filters, bool Explain,
    string? Action = null);
public sealed record LifecyclePeriod(string Start, long New, long Returning, long Resurrecting, long Dormant);
public sealed record LifecycleResponse(string? Event, string Period, int LookbackDays, string Timezone, List<LifecyclePeriod> Periods, double TookMs);

public sealed record WebAnalyticsRequest(string? DateFrom, string? DateTo, string? Interval, List<Filter>? Filters, int? Limit, bool Explain);
public sealed record WebSummary(long Visitors, long Pageviews, long Sessions, long Bounces, double? BounceRate, double? AvgSessionSeconds);
public sealed record WebPoint(string Bucket, long Visitors, long Pageviews);
public sealed record WebPage(string? Pathname, long Pageviews, long Visitors);
public sealed record WebBreakdownRow(string? Value, long Sessions, long Visitors, double BounceRate, double AvgSessionSeconds);
public sealed record WebBreakdown(string Dimension, List<WebBreakdownRow> Rows);
public sealed record WebAnalyticsResponse(
    string Interval, string Timezone, string DateFrom, string DateTo, string PreviousFrom, WebSummary Current, WebSummary Previous,
    List<WebPoint> Series, List<WebPage> Pages, List<WebBreakdown> Breakdowns, double TookMs);
public sealed record WebInsightQuery(List<Filter>? Filters);

public sealed record FunnelCorrelation(string Event, long ConvertedWith, long DroppedWith, double ConvertedShare, double DroppedShare, double OddsRatio);
public sealed record FunnelCorrelationResponse(long Converted, long Dropped, List<FunnelCorrelation> Positive, List<FunnelCorrelation> Negative, int MinPersons,
    double Sampling, double TookMs);

public sealed record FunnelPropertyRequest(
    List<FunnelStep>? Steps, string? DateFrom, string? DateTo, long? WindowSeconds, List<Filter>? Filters,
    string? Event, string? Property, int? Limit, double? Sampling, string? AggregationGroupType = null);
public sealed record FunnelPropertyValue(string Value, long ConvertedWith, long DroppedWith, double ConvertedShare, double DroppedShare,
    double OddsRatio, double? PValue);
public sealed record FunnelPropertyResponse(long Converted, long Dropped, string Event, string Property, List<FunnelPropertyValue> Values,
    int MinPersons, double Sampling, double? TookMs);
