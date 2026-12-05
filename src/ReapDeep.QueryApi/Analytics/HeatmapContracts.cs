using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Analytics;

public sealed record HeatmapRequest(
    string? DateFrom, string? DateTo, string? Pathname, string? Event, string? Viewport, List<Filter>? Filters);

public sealed record HeatmapPoint(int X, int Y, long Count);

public sealed record HeatmapElement(string Selector, string Tag, string Text, long Clicks, long Visitors);

public sealed record HeatmapPage(string Pathname, long Clicks, string? Host);

public sealed record HeatmapResponse(
    List<HeatmapPoint> Points,
    List<HeatmapElement> Elements,
    List<HeatmapPage> Pages,
    string? Host,
    int MaxY,
    long TotalClicks,
    double TookMs);
