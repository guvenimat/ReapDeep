using System.Diagnostics;
using ReapDeep.Analytics.Experiments;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Experiments;

public sealed class ExperimentService(StarRocksClient starRocks, ILogger<ExperimentService> log)
{
    public sealed record VariantRow(string? Variant, long Persons, long Converted, double Mean, double? Variance);
    public sealed record SeriesRow(string? Variant, string Bucket, long Persons, double Outcome);

    public static ExperimentResultsKey Key(Experiment x, DateTime now)
    {
        var (from, _) = ExperimentRules.Range(x.StartDate, x.EndDate, now);
        DateTime? to = x.EndDate is { } end && end < now ? end : null;
        return new ExperimentResultsKey(x.Id, x.FlagKey, x.Variants, x.ControlVariant, x.Metric, x.SecondaryMetrics, x.Analysis, from, to);
    }

    public async Task<ExperimentResults> RunAsync(ProjectContext project, Experiment x, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var (from, to) = ExperimentRules.Range(x.StartDate, x.EndDate, DateTime.UtcNow);
        var interval = to - from <= TimeSpan.FromDays(92) ? "day" : "week";
        using var gate = StarRocksClient.RequestGate();
        var primary = MeasureAsync(project, x, x.Metric, from, to, gate, ct);
        var series = SeriesAsync(project, x, from, to, interval, gate, ct);
        var secondary = x.SecondaryMetrics.Select(m => SecondaryAsync(m, () => MeasureAsync(project, x, m, from, to, gate, ct), log, ct)).ToList();
        var primaryResult = await primary;
        var secondaryResults = await Task.WhenAll(secondary);
        return primaryResult with
        {
            Interval = interval,
            Series = await series,
            Secondary = secondaryResults.ToList(),
            TookMs = sw.Elapsed.TotalMilliseconds,
        };
    }

    async Task<List<ExperimentSeries>> SeriesAsync(ProjectContext project, Experiment x, DateTime from, DateTime to, string interval, SemaphoreSlim gate,
        CancellationToken ct)
    {
        var range = TimeRange.Between(from, to, project.TimeZone);
        var query = ExperimentSql.Series(new SqlBuilder(project.ProjectId, from, to), x.FlagKey, x.Variants.Select(v => v.Key).ToList(), x.Metric,
            interval, range, project.TimeZoneId);
        var rows = await starRocks.QueryAsync(query, r => new SeriesRow(
            r.IsDBNull(0) ? null : r.GetString(0), TimeRange.Format(r.GetDateTime(1)), Convert.ToInt64(r.GetValue(2)),
            r.IsDBNull(3) ? 0 : Convert.ToDouble(r.GetValue(3))), gate, ct);
        return rows.Count == 0
            ? []
            : CumulativeSeries(range.Buckets(interval).Select(TimeRange.Format).ToList(), rows, x.Variants.Select(v => v.Key).ToList(),
                x.Metric.Kind != MetricKinds.Revenue);
    }

    public static List<ExperimentSeries> CumulativeSeries(IReadOnlyList<string> buckets, IReadOnlyList<SeriesRow> rows, IReadOnlyList<string> variants,
        bool percentage)
    {
        var byVariant = rows.Where(r => r.Variant is not null).GroupBy(r => r.Variant!).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        return variants.Select(variant =>
        {
            var found = byVariant.GetValueOrDefault(variant) ?? [];
            long persons = 0;
            double outcome = 0;
            var values = new List<double?>();
            var cumulativePersons = new List<long>();
            foreach (var bucket in buckets)
            {
                var row = found.FirstOrDefault(r => r.Bucket == bucket);
                persons += row?.Persons ?? 0;
                outcome += row?.Outcome ?? 0;
                cumulativePersons.Add(persons);
                values.Add(persons == 0 ? null : Math.Round(percentage ? outcome / persons * 100 : outcome / persons, 4));
            }
            return new ExperimentSeries(variant, buckets.ToList(), values, cumulativePersons);
        }).ToList();
    }

    public static async Task<ExperimentMetricResults> SecondaryAsync(ExperimentMetric metric, Func<Task<ExperimentResults>> measure, ILogger log,
        CancellationToken ct)
    {
        try
        {
            var r = await measure();
            return new ExperimentMetricResults(r.MetricKind, metric, r.Test, r.Variants, r.ExcludedPersons, r.Srm);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Secondary experiment metric {Kind} failed", metric.Kind);
            return new ExperimentMetricResults(metric.Kind ?? MetricKinds.Conversion, metric, "", [], 0, null,
                "This metric could not be calculated. Try again later.");
        }
    }

    async Task<ExperimentResults> MeasureAsync(ProjectContext project, Experiment x, ExperimentMetric metric, DateTime from, DateTime to,
        SemaphoreSlim gate, CancellationToken ct)
    {
        var query = ExperimentSql.Build(new SqlBuilder(project.ProjectId, from, to), x.FlagKey, x.Variants.Select(v => v.Key).ToList(), metric);
        var rows = await starRocks.QueryAsync(query, r => new VariantRow(
            r.IsDBNull(0) ? null : r.GetString(0),
            Convert.ToInt64(r.GetValue(1)),
            r.IsDBNull(2) ? 0 : Convert.ToInt64(r.GetValue(2)),
            r.IsDBNull(3) ? 0 : Convert.ToDouble(r.GetValue(3)),
            r.IsDBNull(4) ? null : Convert.ToDouble(r.GetValue(4))), gate, ct);
        return Analyse(x with { Metric = metric }, rows, from, to);
    }

    public static ExperimentResults Analyse(Experiment x, IReadOnlyList<VariantRow> rows, DateTime from, DateTime to)
    {
        var byKey = rows.Where(r => r.Variant is not null).ToDictionary(r => r.Variant!, StringComparer.Ordinal);
        var excluded = rows.Where(r => r.Variant is null).Sum(r => r.Persons);
        var revenue = x.Metric.Kind == MetricKinds.Revenue;
        var empty = new VariantRow(null, 0, 0, 0, null);
        var control = byKey.GetValueOrDefault(x.ControlVariant) ?? empty;

        var variants = x.Variants.Select(v =>
        {
            var row = byKey.GetValueOrDefault(v.Key) ?? empty;
            var isControl = v.Key == x.ControlVariant;
            var mean = revenue ? row.Mean : row.Persons == 0 ? 0 : (double)row.Converted / row.Persons;
            double? sd = revenue && row.Variance is { } var ? Math.Sqrt(Math.Max(0, var)) : null;
            return new ExperimentVariantResult(v.Key, v.Percentage, isControl, row.Persons, row.Converted, mean, sd,
                isControl ? null : Compare(revenue, control, row));
        }).ToList();

        var srm = ExperimentStats.SampleRatioMismatch(x.Variants.Select(v => ((byKey.GetValueOrDefault(v.Key) ?? empty).Persons, v.Percentage)).ToList());
        return new ExperimentResults(x.Id, x.Metric.Kind ?? MetricKinds.Conversion, revenue ? "welch_t" : "two_proportion_z", x.ControlVariant,
            from, to, variants, excluded, srm is null ? null : new ExperimentSrm(srm.ChiSquare, srm.PValue, srm.Mismatch, ExperimentStats.SrmAlpha),
            "", [], [], 0);
    }

    static ExperimentComparison? Compare(bool revenue, VariantRow control, VariantRow row)
    {
        Comparison? c;
        if (revenue)
            c = control.Persons >= 2 && row.Persons >= 2
                ? ExperimentStats.Welch(control.Persons, control.Mean, Math.Max(0, control.Variance ?? 0), row.Persons, row.Mean, Math.Max(0, row.Variance ?? 0))
                : null;
        else
            c = control.Persons > 0 && row.Persons > 0 ? ExperimentStats.TwoProportion(control.Persons, control.Converted, row.Persons, row.Converted) : null;
        return c is null ? null : new ExperimentComparison(c.Difference, c.DifferenceLow, c.DifferenceHigh, c.RelativeLift, c.RelativeLow, c.RelativeHigh,
            c.Statistic, c.PValue, c.DegreesOfFreedom, c.Significant);
    }
}
