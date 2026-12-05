namespace ReapDeep.Analytics.Sql;

public static class HeatmapSql
{
    public const string Autocapture = "$autocapture";
    public const string Rageclick = "$rageclick";
    public const string Click = "click";
    public const int XBins = 50;
    public const int YBinPixels = 20;
    public const int MaxY = 20_000;
    public const int MaxBins = 5_000;
    public const int MaxElements = 20;
    public const int MaxPages = 50;

    public sealed record Plan(SqlQuery? Points, SqlQuery? Elements, SqlQuery Pages);

    public static Plan Build(long projectId, DateTime fromUtc, DateTime toUtc, string? pathname, string eventName, string viewport,
        IReadOnlyList<Filter>? filters)
    {
        var pages = PagesQuery(projectId, fromUtc, toUtc, viewport, filters);
        if (pathname is null) return new Plan(null, null, pages);
        return new Plan(
            PointsQuery(projectId, fromUtc, toUtc, pathname, eventName, viewport, filters),
            ElementsQuery(projectId, fromUtc, toUtc, pathname, eventName, viewport, filters),
            pages);
    }

    static SqlBuilder Builder(long projectId, DateTime fromUtc, DateTime toUtc, string eventName, string viewport,
        IReadOnlyList<Filter>? filters, string? pathname = null)
    {
        var b = new SqlBuilder(projectId, fromUtc, toUtc);
        b.AddFilters(filters);
        b.Where($"e.event = {b.P(eventName)}");
        if (eventName == Autocapture) b.Where($"{Text(b, "$event_type")} = {b.P(Click)}");
        if (pathname is not null) b.Where($"e.pathname = {b.P(pathname)}");
        AddViewport(b, viewport);
        return b;
    }

    static void AddViewport(SqlBuilder b, string viewport)
    {
        if (viewport == "all") return;
        var width = $"CAST({Text(b, "$viewport_width")} AS INT)";
        if (viewport == "desktop") b.Where($"{width} >= 1024");
        else if (viewport == "tablet") b.Where($"{width} >= 768 AND {width} < 1024");
        else b.Where($"{width} < 768");
    }

    static SqlQuery PointsQuery(long projectId, DateTime fromUtc, DateTime toUtc, string pathname, string eventName, string viewport,
        IReadOnlyList<Filter>? filters)
    {
        var b = Builder(projectId, fromUtc, toUtc, eventName, viewport, filters, pathname);
        var x = Number(b, "$click_x_ratio");
        var y = Number(b, "$click_y");
        var sql = $"""
            WITH clicks AS (
                SELECT
                    LEAST(GREATEST(CAST(FLOOR({x} * 50) AS INT), 0), 49) AS xb,
                    CAST(FLOOR({y} / 20) AS INT) AS yb,
                    {y} AS y
                FROM analytics.events e
                WHERE {b.WhereClause()}
            ),
            bins AS (
                SELECT xb, yb, COUNT(*) AS count
                FROM clicks
                WHERE y >= 0 AND y < 20000
                GROUP BY xb, yb
                ORDER BY count DESC, xb, yb
                LIMIT 5000
            )
            SELECT 0 AS meta, xb AS x, yb AS y, count, 0 AS max_y, 0 AS total_clicks FROM bins
            UNION ALL
            SELECT 1 AS meta, 0 AS x, 0 AS y, 0 AS count,
                   COALESCE(CAST(LEAST(GREATEST(MAX(y), 0), 20000) AS INT), 0) AS max_y,
                   COUNT(*) AS total_clicks
            FROM clicks
            """;
        return b.Build(sql);
    }

    static SqlQuery ElementsQuery(long projectId, DateTime fromUtc, DateTime toUtc, string pathname, string eventName, string viewport,
        IReadOnlyList<Filter>? filters)
    {
        var b = Builder(projectId, fromUtc, toUtc, eventName, viewport, filters, pathname);
        var person = b.Person();
        var selector = $"COALESCE({Text(b, "$el_selector")}, '')";
        var tag = $"COALESCE({Text(b, "$el_tag")}, '')";
        var text = $"COALESCE({Text(b, "$el_text")}, '')";
        return b.Build(b.Select(
            $"{selector} AS selector, {tag} AS tag, {text} AS element_text, COUNT(*) AS clicks, COUNT(DISTINCT {person}) AS visitors",
            "1, 2, 3", "clicks DESC, selector", MaxElements));
    }

    static SqlQuery PagesQuery(long projectId, DateTime fromUtc, DateTime toUtc, string viewport, IReadOnlyList<Filter>? filters)
    {
        var b = Builder(projectId, fromUtc, toUtc, Autocapture, viewport, filters);
        b.Where("e.pathname IS NOT NULL AND e.pathname <> ''");
        return b.Build(b.Select("e.pathname AS pathname, MAX(e.host) AS host, COUNT(*) AS clicks", "e.pathname", "clicks DESC, pathname", MaxPages));
    }

    static string Text(SqlBuilder b, string property) =>
        $"get_json_string(e.properties, {b.P(ColumnMapper.JsonPath(property))})";

    static string Number(SqlBuilder b, string property) =>
        $"CAST({Text(b, property)} AS DOUBLE)";
}
