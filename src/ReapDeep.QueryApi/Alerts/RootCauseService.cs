using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.Analytics.RootCause;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.QueryApi.Insights;

namespace ReapDeep.QueryApi.Alerts;

public sealed class RootCauseService(
    TrendService trends,
    StarRocksClient starRocks,
    RootCauseRepository repository,
    ILogger<RootCauseService> log)
{
    public const string Ready = "ready";
    public const string Unsupported = "unsupported";
    public const string Failed = "failed";

    internal async Task ComputeAsync(AlertRepository.AlertRecord alert, InsightRow insight, ProjectContext project, DateTime now, long alertEventId,
        CancellationToken ct)
    {
        try
        {
            if (insight.Kind != "trends")
            {
                await SaveUnsupportedAsync(alert, alertEventId, "insight_kind", ct);
                return;
            }

            var saved = insight.Query.Deserialize(AppJsonContext.Default.TrendRequest) ??
                        throw new ValidationException(AlertErrors.InsightQuery);
            if (!string.IsNullOrWhiteSpace(saved.Formula))
            {
                await SaveUnsupportedAsync(alert, alertEventId, "formula", ct);
                return;
            }

            var req = saved with { Breakdown = null, Explain = false, Compare = false };
            if (GroupQueryRules.Types(req.Filters, null).Any())
            {
                await SaveUnsupportedAsync(alert, alertEventId, "group", ct);
                return;
            }
            var series = (await trends.PrepareSeriesAsync(project, req, ct))[0];
            var metric = series.Metric ?? "total";
            if (metric is not ("total" or "unique_users" or "sum"))
            {
                await SaveUnsupportedAsync(alert, alertEventId, "metric", ct);
                return;
            }

            var refs = await trends.ResolveCohortsAsync(project, req, ct);
            var span = AlertRules.Span(alert.WindowUnit);
            var currentFrom = now - span;
            var currentTo = now;
            var baselineFrom = now - span - span;
            var dimensions = AlertRules.DefaultRootCauseDimensions
                .Concat(alert.DimensionList())
                .DistinctBy(d => (d.Scope, d.Property))
                .ToList();
            if (dimensions.Any(d => d.Scope == "group"))
            {
                await SaveUnsupportedAsync(alert, alertEventId, "group", ct);
                return;
            }

            using var gate = StarRocksClient.RequestGate();
            var totalTask = starRocks.QueryAsync(RootCauseSql.Totals(() => new SqlBuilder(alert.ProjectId, baselineFrom, currentTo),
                series, metric, req.Deduplicate, currentFrom, req.Filters, refs), ReadTotal, gate, ct);
            var segmentTasks = dimensions.Select(d => starRocks.QueryAsync(
                RootCauseSql.Segments(() => new SqlBuilder(alert.ProjectId, baselineFrom, currentTo),
                    series, metric, req.Deduplicate, new Breakdown(d.Scope, d.Property, null), currentFrom, req.Filters, refs),
                ReadSegment, gate, ct)).ToList();
            await Task.WhenAll(segmentTasks.Cast<Task>().Append(totalTask));
            var total = (await totalTask).FirstOrDefault() ?? new RootCauseTotalRow(0, 0);
            var inputs = dimensions.Select((d, i) => new RootCauseDimensionInput(d.Scope, d.Property,
                segmentTasks[i].Result.Select(r => new RootCausePoint(r.Value, r.Current, r.Baseline)).ToList())).ToList();
            var result = RootCauseStats.Compute(metric, alert.WindowUnit, currentFrom, currentTo, baselineFrom, currentFrom,
                total.Current, total.Baseline, inputs);
            await repository.SaveAsync(alertEventId, alert.ProjectId, Ready,
                JsonSerializer.Serialize(result, AppJsonContext.Default.RootCauseResult), null, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Root cause failed for alert {Alert}, event {Event}", alert.Id, alertEventId);
            try
            {
                await repository.SaveAsync(alertEventId, alert.ProjectId, Failed, null, ErrorText(e), ct);
            }
            catch (Exception saveError)
            {
                log.LogWarning(saveError, "Root cause failure could not be stored for alert {Alert}, event {Event}", alert.Id, alertEventId);
            }
        }
    }

    async Task SaveUnsupportedAsync(AlertRepository.AlertRecord alert, long alertEventId, string reason, CancellationToken ct) =>
        await repository.SaveAsync(alertEventId, alert.ProjectId, Unsupported, null, reason, ct);

    static RootCauseTotalRow ReadTotal(MySqlConnector.MySqlDataReader r) =>
        new(Number(r, 0), Number(r, 1));

    static RootCauseSegmentRow ReadSegment(MySqlConnector.MySqlDataReader r) =>
        new(r.GetString(0), Number(r, 1), Number(r, 2));

    static double Number(MySqlConnector.MySqlDataReader r, int index) =>
        r.IsDBNull(index) ? 0 : Convert.ToDouble(r.GetValue(index));

    static string ErrorText(Exception e)
    {
        var text = string.Join(' ', e.Message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= 300 ? text : text[..300];
    }
}
