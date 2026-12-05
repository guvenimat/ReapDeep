using System.Diagnostics;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Actions;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Cohorts;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Analytics;

public sealed class PathService(StarRocksClient starRocks, CohortService cohorts, ActionRepository actions)
{
    const int NodesPerStep = 8;
    const int MaxPaths = 25;

    sealed record Plan(string StartEvent, int Depth, SqlQuery Steps, SqlQuery Sequences);

    public async Task<ExplainResponse> ExplainAsync(ProjectContext project, PathsRequest req, CancellationToken ct)
    {
        var plan = await BuildPlanAsync(project, req, ct);
        return await starRocks.ExplainAsync([plan.Steps, plan.Sequences], ct);
    }

    public async Task<PathsResponse> RunAsync(ProjectContext project, PathsRequest req, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var plan = await BuildPlanAsync(project, req, ct);
        var stepRows = starRocks.QueryAsync(plan.Steps, r => (Step: Convert.ToInt32(r.GetValue(0)), Node: r.GetString(1), Persons: r.GetInt64(2)), ct);
        var pathRows = starRocks.QueryAsync(plan.Sequences, r => (Path: r.GetString(0), Persons: r.GetInt64(1)), ct);
        await Task.WhenAll(stepRows, pathRows);

        var steps = stepRows.Result
            .GroupBy(r => r.Step)
            .OrderBy(g => g.Key)
            .Select(g => new PathStep(g.Key, g.Sum(r => r.Persons), g
                .OrderByDescending(r => r.Persons).ThenBy(r => r.Node, StringComparer.Ordinal)
                .Take(NodesPerStep)
                .Select(r => new PathNode(r.Node, r.Persons))
                .ToList()))
            .ToList();
        var paths = pathRows.Result.Select(r => new PathSequence(r.Path.Split(PathSql.Separator).ToList(), r.Persons)).ToList();

        return new PathsResponse(plan.StartEvent, plan.Depth, steps.FirstOrDefault()?.Persons ?? 0, steps, paths, sw.Elapsed.TotalMilliseconds);
    }

    async Task<Plan> BuildPlanAsync(ProjectContext project, PathsRequest req, CancellationToken ct)
    {
        GroupQueryRules.EnsureNoGroupOptions(req.Filters, null, "paths");
        var start = (await actions.ApplyAsync(project.ProjectId, [new Series(req.StartEvent ?? "", null, null, req.StartAction, null)], ct))[0];
        var startEvent = Ensure.NotBlank(start.Event, "start_event");
        var depth = Ensure.InRange(req.Depth ?? 4, 2, 6, "depth");
        var window = Ensure.InRange(req.WindowSeconds ?? 86_400, 60, 7 * 86_400, "window_seconds");
        var pageviewPaths = req.PageviewPaths ?? true;
        var range = TimeRange.Parse(req.DateFrom, req.DateTo, project.TimeZone, TimeSpan.FromDays(7));
        var refs = await cohorts.ResolveAsync(project, req.Filters, null, ct);

        SqlBuilder NewBuilder()
        {
            var b = new SqlBuilder(project.ProjectId, range.FromUtc, range.ToUtc);
            b.AddFilters(req.Filters, refs);
            return b;
        }
        return new Plan(startEvent, depth,
            PathSql.Steps(NewBuilder(), startEvent, start.Events, depth, window, pageviewPaths),
            PathSql.Sequences(NewBuilder(), startEvent, start.Events, depth, window, pageviewPaths, MaxPaths));
    }
}
