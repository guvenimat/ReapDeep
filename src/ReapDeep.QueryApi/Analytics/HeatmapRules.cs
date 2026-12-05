using ReapDeep.Analytics;
using ReapDeep.Analytics.Sql;

namespace ReapDeep.QueryApi.Analytics;

public static class HeatmapRules
{
    public static readonly string[] Events = [HeatmapSql.Autocapture, HeatmapSql.Rageclick];
    public static readonly string[] Viewports = ["all", "desktop", "tablet", "mobile"];

    public static string Event(string? value) => Ensure.OneOf(value ?? HeatmapSql.Autocapture, "event", Events);

    public static string Viewport(string? value) => Ensure.OneOf(value ?? "all", "viewport", Viewports);

    public static string? Pathname(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var path = value.Trim();
        Ensure.That(path.StartsWith('/') && path.Length <= 1000, HeatmapErrors.InvalidPathname);
        return path;
    }

    public static void EnsureEventFilters(IEnumerable<Filter>? filters)
    {
        foreach (var filter in filters ?? [])
            Ensure.That((filter.Scope is null or "event") && filter.GroupType is null, HeatmapErrors.EventFiltersOnly);
    }
}
