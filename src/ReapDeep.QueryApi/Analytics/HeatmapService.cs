using System.Diagnostics;
using MySqlConnector;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Analytics;

public sealed class HeatmapService(StarRocksClient starRocks)
{
    sealed record PointRow(bool Meta, int X, int Y, long Count, int MaxY, long TotalClicks);
    sealed record ElementRow(string Selector, string Tag, string Text, long Clicks, long Visitors);
    sealed record PageRow(string Pathname, long Clicks, string? Host);

    public async Task<HeatmapResponse> RunAsync(ProjectContext project, HeatmapRequest req, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var pathname = HeatmapRules.Pathname(req.Pathname);
        var eventName = HeatmapRules.Event(req.Event);
        var viewport = HeatmapRules.Viewport(req.Viewport);
        HeatmapRules.EnsureEventFilters(req.Filters);
        var range = TimeRange.Parse(req.DateFrom, req.DateTo, project.TimeZone, TimeSpan.FromDays(7));
        var plan = HeatmapSql.Build(project.ProjectId, range.FromUtc, range.ToUtc, pathname, eventName, viewport, req.Filters);

        using var gate = StarRocksClient.RequestGate();
        var pagesTask = starRocks.QueryAsync(plan.Pages, r => new PageRow(r.GetString(0), Convert.ToInt64(r.GetValue(2)), r.IsDBNull(1) ? null : r.GetString(1)), gate, ct);
        if (plan.Points is null || plan.Elements is null)
        {
            var pagesOnly = await pagesTask;
            return new HeatmapResponse([], [], Pages(pagesOnly), Host(pagesOnly, pathname), 0, 0, sw.Elapsed.TotalMilliseconds);
        }

        var pointsTask = starRocks.QueryAsync(plan.Points, r => new PointRow(
            Convert.ToInt32(r.GetValue(0)) == 1,
            Convert.ToInt32(r.GetValue(1)),
            Convert.ToInt32(r.GetValue(2)),
            Convert.ToInt64(r.GetValue(3)),
            r.IsDBNull(4) ? 0 : Convert.ToInt32(r.GetValue(4)),
            Convert.ToInt64(r.GetValue(5))), gate, ct);
        var elementsTask = starRocks.QueryAsync(plan.Elements, r => new ElementRow(
            r.GetString(0), r.GetString(1), r.GetString(2), Convert.ToInt64(r.GetValue(3)), Convert.ToInt64(r.GetValue(4))), gate, ct);
        await Task.WhenAll(pointsTask, elementsTask, pagesTask);

        var points = pointsTask.Result;
        var meta = points.FirstOrDefault(row => row.Meta);
        return new HeatmapResponse(
            points.Where(row => !row.Meta).Select(row => new HeatmapPoint(row.X, row.Y, row.Count)).ToList(),
            elementsTask.Result.Select(row => new HeatmapElement(row.Selector, row.Tag, row.Text, row.Clicks, row.Visitors)).ToList(),
            Pages(pagesTask.Result),
            Host(pagesTask.Result, pathname),
            meta?.MaxY ?? 0,
            meta?.TotalClicks ?? 0,
            sw.Elapsed.TotalMilliseconds);
    }

    static List<HeatmapPage> Pages(IEnumerable<PageRow> rows) =>
        rows.Select(row => new HeatmapPage(row.Pathname, row.Clicks, row.Host)).ToList();

    static string? Host(IEnumerable<PageRow> rows, string? pathname) =>
        rows.FirstOrDefault(row => row.Pathname == pathname && row.Host is not null)?.Host ??
        rows.FirstOrDefault(row => row.Host is not null)?.Host;
}
