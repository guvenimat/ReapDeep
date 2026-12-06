using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Analytics;
using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.QueryApi.Insights;

namespace ReapDeep.QueryApi.Ai;

public static class DashboardDraftRules
{
    public const int MinInsights = 2;
    public const int MaxInsights = 8;
    public const string ActionPrefix = "action:";

    public static readonly string[] Kinds = ["trends", "funnels", "retention"];

    public static JsonElement TrendSaved(TrendRequest request) => Serialize(new SavedTrendQuery(
        [.. (request.Series ?? []).Select(s => new SavedTrendSeries(Reference(s.Event, s.Action), s.Metric ?? "total", s.Property, s.GroupType))],
        request.Interval, request.Filters ?? [], request.Breakdown, request.Deduplicate, "line", request.Formula, request.Compare),
        AppJsonContext.Default.SavedTrendQuery);

    public static JsonElement FunnelSaved(FunnelRequest request)
    {
        var filters = request.Steps?.Select(s => s.Filters ?? []).ToList();
        if (filters is not null && filters.All(f => f.Count == 0)) filters = null;
        return Serialize(new SavedFunnelQuery(
            [.. (request.Steps ?? []).Select(s => Reference(s.Event, s.Action))],
            filters, request.WindowSeconds ?? 7 * 24 * 3600, request.Filters ?? [], request.Breakdown, request.Sampling ?? 1,
            request.AggregationGroupType), AppJsonContext.Default.SavedFunnelQuery);
    }

    public static JsonElement RetentionSaved(RetentionRequest request)
    {
        var start = Reference(request.StartEvent ?? "", request.StartAction);
        var back = Reference(request.ReturnEvent ?? "", request.ReturnAction);
        if (string.IsNullOrWhiteSpace(request.ReturnEvent) && string.IsNullOrWhiteSpace(request.ReturnAction)) back = start;
        return Serialize(new SavedRetentionQuery(start, back, request.Period ?? "week", request.Periods ?? 8, request.Filters ?? []),
            AppJsonContext.Default.SavedRetentionQuery);
    }

    public static TrendRequest TrendRequestFromSaved(JsonElement saved, string from, string to)
    {
        var query = Deserialize(saved, AppJsonContext.Default.SavedTrendQuery);
        return new TrendRequest(
            [.. query.Series.Select(SeriesFromSaved)], from, to, query.Interval, query.Filters, query.Breakdown, query.Deduplicate, false,
            query.Formula, query.Compare);
    }

    public static FunnelRequest FunnelRequestFromSaved(JsonElement saved, string from, string to)
    {
        var query = Deserialize(saved, AppJsonContext.Default.SavedFunnelQuery);
        var steps = query.Steps.Select((step, i) =>
        {
            var filters = query.StepFilters is { } all && i < all.Count ? all[i] : null;
            return step.StartsWith(ActionPrefix, StringComparison.Ordinal)
                ? new FunnelStep("", filters, step[ActionPrefix.Length..])
                : new FunnelStep(step, filters);
        }).ToList();
        return new FunnelRequest(steps, from, to, query.WindowSeconds, query.Filters, query.Breakdown, query.Sampling, false,
            query.AggregationGroupType);
    }

    public static RetentionRequest RetentionRequestFromSaved(JsonElement saved, string from, string to)
    {
        var query = Deserialize(saved, AppJsonContext.Default.SavedRetentionQuery);
        var (startEvent, startAction) = Split(query.StartEvent);
        var (returnEvent, returnAction) = Split(query.ReturnEvent);
        return new RetentionRequest(startEvent, returnEvent, query.Period, query.Periods, from, to, query.Filters, false, startAction, returnAction);
    }

    public static void EnsureEnough(int count) =>
        Ensure.That(count >= MinInsights, AiErrors.InvalidDashboardDraft);

    public static DashboardDraftWarning Warning(string? name, string reason)
    {
        var clean = name?.Trim();
        return new(string.IsNullOrEmpty(clean) ? "(unnamed)" : clean, reason);
    }

    static Series SeriesFromSaved(SavedTrendSeries series)
    {
        var (eventName, action) = Split(series.Event);
        return new Series(eventName, series.Metric, series.Property, action, null, series.GroupType);
    }

    static (string Event, string? Action) Split(string reference) =>
        reference.StartsWith(ActionPrefix, StringComparison.Ordinal)
            ? ("", reference[ActionPrefix.Length..])
            : (reference, null);

    static string Reference(string? eventName, string? action) =>
        !string.IsNullOrWhiteSpace(action) ? ActionPrefix + action : eventName ?? "";

    static JsonElement Serialize<T>(T value, JsonTypeInfo<T> type) => JsonSerializer.SerializeToElement(value, type);

    static T Deserialize<T>(JsonElement value, JsonTypeInfo<T> type) =>
        JsonSerializer.Deserialize(value, type) ?? throw new JsonException("empty");
}
