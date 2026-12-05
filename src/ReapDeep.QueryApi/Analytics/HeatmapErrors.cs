using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Analytics;

public static class HeatmapErrors
{
    public static readonly ApiError InvalidPathname =
        new("analysis.heatmap_invalid_pathname", "pathname must start with / and be at most 1000 characters");

    public static readonly ApiError EventFiltersOnly =
        new("analysis.heatmap_event_filters_only", "Heatmap filters support event properties only");
}
