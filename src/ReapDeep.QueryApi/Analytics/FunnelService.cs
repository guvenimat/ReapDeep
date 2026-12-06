using System.Diagnostics;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Experiments;
using ReapDeep.Analytics.Groups;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Actions;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Cohorts;
using ReapDeep.QueryApi.Groups;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Analytics;

public sealed class FunnelService(StarRocksClient starRocks, CohortService cohorts, ActionRepository actions, GroupRepository groups)
{
    const long DefaultWindowSeconds = 7 * 24 * 3600;
    const long MaxWindowSeconds = 90 * 24 * 3600;
    public const int MaxPersons = 10_000;

    sealed record Plan(List<FunnelStep> Steps, long WindowSeconds, double Sampling, List<(string? Cohort, SqlQuery Query)> Queries, SqlQuery Times);

    public async Task<ExplainResponse> ExplainAsync(ProjectContext project, FunnelRequest req, CancellationToken ct)
    {
        var plan = await BuildPlanAsync(project, req, ct);
        return await starRocks.ExplainAsync([.. plan.Queries.Select(q => q.Query), plan.Times], ct);
    }

    public async Task ValidateAsync(ProjectContext project, FunnelRequest req, CancellationToken ct) =>
        _ = await BuildPlanAsync(project, req, ct);

    public async Task<FunnelResponse> RunAsync(ProjectContext project, FunnelRequest req, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var plan = await BuildPlanAsync(project, req, ct);
        using var gate = StarRocksClient.RequestGate();
        var timesTask = starRocks.QueryAsync(plan.Times, r => ReadTimes(r, plan.Steps.Count), gate, ct);
        var perQuery = await Task.WhenAll(plan.Queries.Select(async q =>
        {
            var found = await starRocks.QueryAsync(q.Query, r => (
                Breakdown: q.Cohort ?? (r.IsDBNull(0) ? null : r.GetString(0)),
                Counts: Enumerable.Range(1, plan.Steps.Count)
                    .Select(i => r.IsDBNull(i) ? 0L : ScaleCount(Convert.ToInt64(r.GetValue(i)), plan.Sampling))
                    .ToArray()), gate, ct);
            return found.Count == 0 && q.Cohort is not null ? [(q.Cohort, new long[plan.Steps.Count])] : found;
        }));
        var rows = perQuery.SelectMany(r => r).ToList();

        var results = rows.Select(row => new FunnelResult(row.Breakdown, plan.Steps.Select((step, i) => new FunnelStepResult(
            Step: i + 1,
            Event: step.Event,
            Count: row.Counts[i],
            ConversionFromFirst: Ratio(row.Counts[i], row.Counts[0]),
            ConversionFromPrevious: i == 0 ? 1 : Ratio(row.Counts[i], row.Counts[i - 1]))).ToList())).ToList();

        var times = (await timesTask).SingleOrDefault();
        return new FunnelResponse(plan.WindowSeconds, plan.Sampling, results, sw.Elapsed.TotalMilliseconds, times);
    }

    public async Task<FunnelPersonsResponse> PersonsAsync(ProjectContext project, FunnelPersonsRequest req, CancellationToken ct)
    {
        if (req.AggregationGroupType is not null) throw new ValidationException(GroupErrors.GroupFunnelDrilldownUnsupported);
        await EnsureGroupTypesAsync(project, req.Filters, null, null, ct);
        var sw = Stopwatch.StartNew();
        var steps = Steps(await actions.ApplyAsync(project.ProjectId, req.Steps ?? [], ct));
        var window = Window(req.WindowSeconds);
        var kind = Ensure.OneOf(req.Kind ?? FunnelSql.Dropped, "kind", FunnelSql.Dropped, FunnelSql.Converted);
        var step = Ensure.InRange(req.Step ?? 1, 1, kind == FunnelSql.Dropped ? steps.Count - 1 : steps.Count, "step");
        var limit = Ensure.InRange(req.Limit ?? 100, 1, MaxPersons, "limit");

        var range = TimeRange.Parse(req.DateFrom, req.DateTo, project.TimeZone, TimeSpan.FromDays(30));
        var b = new SqlBuilder(project.ProjectId, range.FromUtc, range.ToUtc);
        b.AddFilters(req.Filters, await cohorts.ResolveAsync(project, req.Filters, null, ct));
        var rows = await starRocks.QueryAsync(FunnelSql.Persons(b, steps, window, step, kind, limit),
            r => (Person: r.GetString(0), Total: Convert.ToInt64(r.GetValue(1))), ct);

        var persons = await cohorts.DescribeAsync(project, rows.Select(r => r.Person).ToList(), ct);
        return new FunnelPersonsResponse(step, kind, rows.Count == 0 ? 0 : rows[0].Total, persons, sw.Elapsed.TotalMilliseconds);
    }

    public async Task<FunnelCorrelationResponse> CorrelationAsync(ProjectContext project, FunnelRequest req, CancellationToken ct)
    {
        if (req.AggregationGroupType is not null) throw new ValidationException(GroupErrors.GroupFunnelDrilldownUnsupported);
        await EnsureGroupTypesAsync(project, req.Filters, null, null, ct);
        var sw = Stopwatch.StartNew();
        var steps = Steps(await actions.ApplyAsync(project.ProjectId, req.Steps ?? [], ct));
        var window = Window(req.WindowSeconds);
        var sampling = Sampling(req.Sampling);
        var range = TimeRange.Parse(req.DateFrom, req.DateTo, project.TimeZone, TimeSpan.FromDays(30));
        var b = new SqlBuilder(project.ProjectId, range.FromUtc, range.ToUtc);
        b.AddFilters(req.Filters, await cohorts.ResolveAsync(project, req.Filters, null, ct));
        var rows = await starRocks.QueryAsync(FunnelSql.Correlation(b, steps, window, 300, sampling), r => (
            Event: r.GetString(0), ConvertedWith: Convert.ToInt64(r.GetValue(1)), DroppedWith: Convert.ToInt64(r.GetValue(2)),
            Converted: Convert.ToInt64(r.GetValue(3)), Dropped: Convert.ToInt64(r.GetValue(4))), ct);
        var (converted, dropped) = rows.Count == 0 ? (0L, 0L) : (rows[0].Converted, rows[0].Dropped);
        var scored = rows.Select(r =>
        {
            var odds = FunnelSql.OddsRatio(r.ConvertedWith, converted, r.DroppedWith, dropped);
            return new FunnelCorrelation(r.Event, ScaleCount(r.ConvertedWith, sampling), ScaleCount(r.DroppedWith, sampling),
                converted == 0 ? 0 : Math.Round(r.ConvertedWith / (double)converted, 4),
                dropped == 0 ? 0 : Math.Round(r.DroppedWith / (double)dropped, 4), Math.Round(odds, 3));
        }).ToList();
        const int Top = 8;
        return new FunnelCorrelationResponse(ScaleCount(converted, sampling), ScaleCount(dropped, sampling),
            [.. scored.Where(c => c.OddsRatio >= FunnelSql.MinOddsRatio).OrderByDescending(c => c.OddsRatio).ThenBy(c => c.Event, StringComparer.Ordinal).Take(Top)],
            [.. scored.Where(c => c.OddsRatio <= 1 / FunnelSql.MinOddsRatio).OrderBy(c => c.OddsRatio).ThenBy(c => c.Event, StringComparer.Ordinal).Take(Top)],
            FunnelSql.MinCorrelationPersons, sampling, sw.Elapsed.TotalMilliseconds);
    }

    public async Task<FunnelPropertyResponse> PropertyCorrelationAsync(ProjectContext project, FunnelPropertyRequest req, CancellationToken ct)
    {
        if (req.AggregationGroupType is not null) throw new ValidationException(GroupErrors.GroupFunnelDrilldownUnsupported);
        await EnsureGroupTypesAsync(project, req.Filters, null, null, ct);
        var sw = Stopwatch.StartNew();
        var steps = Steps(await actions.ApplyAsync(project.ProjectId, req.Steps ?? [], ct));
        var window = Window(req.WindowSeconds);
        var eventName = Ensure.NotBlank(req.Event, "event");
        var property = ColumnMapper.Validate(Ensure.NotBlank(req.Property, "property"));
        var limit = Ensure.InRange(req.Limit ?? 25, 1, 100, "limit");
        var sampling = Sampling(req.Sampling);
        var range = TimeRange.Parse(req.DateFrom, req.DateTo, project.TimeZone, TimeSpan.FromDays(30));
        var b = new SqlBuilder(project.ProjectId, range.FromUtc, range.ToUtc);
        b.AddFilters(req.Filters, await cohorts.ResolveAsync(project, req.Filters, null, ct));
        var rows = await starRocks.QueryAsync(FunnelSql.PropertyCorrelation(b, steps, window, eventName, property, limit, sampling), r => (
            Value: r.GetString(0), ConvertedWith: Convert.ToInt64(r.GetValue(1)), DroppedWith: Convert.ToInt64(r.GetValue(2)),
            Converted: Convert.ToInt64(r.GetValue(3)), Dropped: Convert.ToInt64(r.GetValue(4))), ct);
        var converted = rows.Count == 0 ? 0 : rows[0].Converted;
        var dropped = rows.Count == 0 ? 0 : rows[0].Dropped;
        var values = rows.Select(r =>
        {
            double? p = converted > 0 && dropped > 0
                ? ExperimentStats.TwoProportion(converted, r.ConvertedWith, dropped, r.DroppedWith).PValue
                : null;
            return new FunnelPropertyValue(r.Value, ScaleCount(r.ConvertedWith, sampling), ScaleCount(r.DroppedWith, sampling),
                converted == 0 ? 0 : Math.Round(r.ConvertedWith / (double)converted, 4),
                dropped == 0 ? 0 : Math.Round(r.DroppedWith / (double)dropped, 4),
                Math.Round(FunnelSql.OddsRatio(r.ConvertedWith, converted, r.DroppedWith, dropped), 3), p);
        }).OrderByDescending(v => v.OddsRatio).ThenBy(v => v.Value, StringComparer.Ordinal).ToList();
        return new FunnelPropertyResponse(ScaleCount(converted, sampling), ScaleCount(dropped, sampling), eventName, property, values,
            FunnelSql.MinCorrelationPersons, sampling, sw.Elapsed.TotalMilliseconds);
    }

    async Task<Plan> BuildPlanAsync(ProjectContext project, FunnelRequest req, CancellationToken ct)
    {
        var steps = Steps(await actions.ApplyAsync(project.ProjectId, req.Steps ?? [], ct));
        var window = Window(req.WindowSeconds);
        var sampling = Sampling(req.Sampling);
        var groupType = string.IsNullOrWhiteSpace(req.AggregationGroupType) ? null : req.AggregationGroupType;
        if (groupType is not null) GroupRules.ValidateType(groupType);
        await EnsureGroupTypesAsync(project, req.Filters, req.Breakdown, groupType, ct);
        QueryValidation.ValidateFunnel(req with { Steps = steps, WindowSeconds = window, Sampling = sampling, AggregationGroupType = groupType }, project.TimeZone);

        var range = TimeRange.Parse(req.DateFrom, req.DateTo, project.TimeZone, TimeSpan.FromDays(30));
        var refs = await cohorts.ResolveAsync(project, req.Filters, req.Breakdown, ct);

        SqlBuilder NewBuilder(CohortRef? cohort)
        {
            var b = new SqlBuilder(project.ProjectId, range.FromUtc, range.ToUtc);
            b.AddFilters(req.Filters, refs);
            if (cohort is not null) b.InCohort(cohort);
            return b;
        }

        List<(string?, SqlQuery)> queries = req.Breakdown?.Scope == "cohort"
            ? req.Breakdown.CohortIds!.Distinct().Select(id => ((string?)refs[id].Name, FunnelSql.Build(NewBuilder(refs[id]), steps, window, null, sampling, groupType))).ToList()
            : [(null, FunnelSql.Build(NewBuilder(null), steps, window, req.Breakdown, sampling, groupType))];
        return new Plan(steps, window, sampling, queries, FunnelSql.Times(NewBuilder(null), steps, window, sampling, groupType));
    }

    async Task EnsureGroupTypesAsync(ProjectContext project, IEnumerable<Filter>? filters, Breakdown? breakdown, string? extra, CancellationToken ct)
    {
        foreach (var type in GroupQueryRules.Types(filters, breakdown, extra).Distinct(StringComparer.Ordinal))
            await groups.EnsureActiveAsync(project.ProjectId, type, ct);
    }

    static List<FunnelStep> Steps(List<FunnelStep>? requested)
    {
        var steps = requested ?? [];
        Ensure.That(steps.Count is >= 2 and <= 8, AnalysisErrors.StepsMustContainItems);
        Ensure.That(steps.All(s => !string.IsNullOrEmpty(s.Event)), AnalysisErrors.StepRequiresEvent);
        Ensure.That(steps.Sum(s => s.Filters?.Count ?? 0) <= SqlBuilder.MaxFilters, AnalysisErrors.TooManyStepFilters(SqlBuilder.MaxFilters));
        return steps;
    }

    static long Window(long? requested)
    {
        var window = requested ?? DefaultWindowSeconds;
        Ensure.That(window is >= 1 and <= MaxWindowSeconds, AnalysisErrors.WindowOutOfRange);
        return window;
    }

    static double Sampling(double? requested)
    {
        var sampling = requested ?? 1;
        Ensure.That(sampling is >= 0.01 and <= 1, AnalysisErrors.SamplingMustBetween);
        return sampling;
    }

    public static long ScaleCount(long value, double sampling) => (long)Math.Round(value / sampling);

    static FunnelTimes ReadTimes(MySqlConnector.MySqlDataReader r, int stepCount)
    {
        double? Read(int i) => r.IsDBNull(i) ? null : Math.Round(Convert.ToDouble(r.GetValue(i)), 1);
        var steps = Enumerable.Range(2, stepCount - 1).Select((k, j) =>
            new FunnelStepTime(k, r.IsDBNull(j * 3) ? 0 : Convert.ToInt64(r.GetValue(j * 3)), Read(j * 3 + 1), Read(j * 3 + 2))).ToList();
        var last = (stepCount - 1) * 3;
        return new FunnelTimes(steps, Read(last), Read(last + 1));
    }

    static double Ratio(long a, long b) => b == 0 ? 0 : Math.Round((double)a / b, 4);
}
