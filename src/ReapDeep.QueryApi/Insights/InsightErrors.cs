using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Insights;

public static class InsightErrors
{
    public static ApiError TooManyDashboardItems(object? maxItems) =>
        new("insight.too_many_dashboard_items", $"A dashboard can hold at most {maxItems} insights");

    public static ApiError DescriptionCharacters(object? maxDescriptionLength) =>
        new("insight.description_characters", $"description can be at most {maxDescriptionLength} characters");

    public static readonly ApiError DashboardNotFound = new("dashboard.not_found", "Dashboard not found");

    public static readonly ApiError InsightIdsContainsUnknownInsight = new("insight.insight_ids_contains_unknown_insight", "insight_ids contains an unknown insight");

    public static readonly ApiError DashboardInsightsCount = new("dashboard.insights_count", "A dashboard needs between 1 and 8 insights");

    public static ApiError InvalidDashboardInsight(object? name, object? reason) =>
        new("dashboard.invalid_insight", $"Insight '{name}' is not valid: {reason}");

    public static readonly ApiError QueryMustJsonObject = new("insight.query_must_json_object", "query must be a JSON object");

    public static readonly ApiError QueryTooLarge = new("insight.query_too_large", "query is too large");

    public static readonly ApiError InsightNotFound = new("insight.not_found", "Insight not found");
}
