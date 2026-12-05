using System.Diagnostics;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Experiments;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Currency;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Experiments;

public sealed class ExperimentService(StarRocksClient starRocks, CurrencyRepository currencies, ILogger<ExperimentService> log)
{
    public sealed record VariantRow(string? Variant, long Persons, long Converted, double Mean, double? Variance);
    public sealed record SeriesRow(string? Variant, string Bucket, long Persons, double Outcome);

    public static ExperimentResultsKey Key(Experiment x, DateTime now, string? currency = null)
    {
        var (from, _) = ExperimentRules.Range(x.StartDate, x.EndDate, now);
        DateTime? to = x.EndDate is { } end && end < now ? end : null;
        return new ExperimentResultsKey(x.Id, x.FlagKey, x.Variants, x.ControlVariant, x.Metric, x.SecondaryMetrics, x.Analysis, from, to, currency);
    }

    public Task<ExperimentResults> RunAsync(ProjectContext project, Experiment x, CancellationToken ct) =>
        RunAsync(project, x, null, ct);

    public async Task<ExperimentResults> RunAsync(ProjectContext project, Experiment x, CurrencySettings? settings, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var currency = settings ?? await currencies.GetAsync(project.ProjectId, ct);
        var conversion = CurrencyRules.Conversion(currency);
        var baseCurrency = x.Metric.Kind == MetricKinds.Revenue ? conversion?.BaseCurrency : null;
        var (from, to) = ExperimentRules.Range(x.StartDate, x.EndDate, DateTime.UtcNow);
        var interval = to - from <= TimeSpan.FromDays(92) ? "day" : "week";
        using var gate = StarRocksClient.RequestGate();
        var primary = MeasureAsync(project, x, x.Metric, from, to, conversion, baseCurrency, gate, ct);
        var series = SeriesAsync(project, x, from, to, interval, conversion, gate, ct);
        var secondary = x.SecondaryMetrics.Select(m => SecondaryAsync(m, x.Analysis, () => MeasureAsync(project, x, m, from, to, conversion, null, gate, ct), log, ct)).ToList();
        var primaryResult = await primary;
        var secondaryResults = await Task.WhenAll(secondary);
        return primaryResult with
        {
            Interval = interval,
            Series = await series,
            Secondary = AdjustAcrossMetrics(secondaryResults.ToList(), x.Analysis.Correction ?? ExperimentCorrections.None),
            TookMs = sw.Elapsed.TotalMilliseconds,
        };
    }

    async Task<List<ExperimentSeries>> SeriesAsync(ProjectContext project, Experiment x, DateTime from, DateTime to, string interval,
        CurrencyConversion? conversion, SemaphoreSlim gate, CancellationToken ct)
    {
        var range = TimeRange.Between(from, to, project.TimeZone);
        var query = ExperimentSql.Series(new SqlBuilder(project.ProjectId, from, to), x.FlagKey, x.Variants.Select(v => v.Key).ToList(), x.Metric,
            interval, range, project.TimeZoneId, conversion);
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

    public static async Task<ExperimentMetricResults> SecondaryAsync(ExperimentMetric metric, ExperimentAnalysis analysis, Func<Task<ExperimentResults>> measure,
        ILogger log, CancellationToken ct)
    {
        try
        {
            var r = await measure();
            return new ExperimentMetricResults(r.MetricKind, metric, r.Analysis, r.Test, r.Variants, r.ExcludedPersons, r.Srm);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Secondary experiment metric {Kind} failed", metric.Kind);
            return new ExperimentMetricResults(metric.Kind ?? MetricKinds.Conversion, metric, analysis, "", [], 0, null,
                "This metric could not be calculated. Try again later.");
        }
    }

    async Task<ExperimentResults> MeasureAsync(ProjectContext project, Experiment x, ExperimentMetric metric, DateTime from, DateTime to,
        CurrencyConversion? conversion, string? baseCurrency, SemaphoreSlim gate, CancellationToken ct)
    {
        var query = ExperimentSql.Build(new SqlBuilder(project.ProjectId, from, to), x.FlagKey, x.Variants.Select(v => v.Key).ToList(), metric, conversion);
        var rows = await starRocks.QueryAsync(query, r => new VariantRow(
            r.IsDBNull(0) ? null : r.GetString(0),
            Convert.ToInt64(r.GetValue(1)),
            r.IsDBNull(2) ? 0 : Convert.ToInt64(r.GetValue(2)),
            r.IsDBNull(3) ? 0 : Convert.ToDouble(r.GetValue(3)),
            r.IsDBNull(4) ? null : Convert.ToDouble(r.GetValue(4))), gate, ct);
        return Analyse(x with { Metric = metric }, rows, from, to, baseCurrency);
    }

    public static ExperimentResults Analyse(Experiment x, IReadOnlyList<VariantRow> rows, DateTime from, DateTime to, string? baseCurrency = null)
    {
        var byKey = rows.Where(r => r.Variant is not null).ToDictionary(r => r.Variant!, StringComparer.Ordinal);
        var excluded = rows.Where(r => r.Variant is null).Sum(r => r.Persons);
        var revenue = x.Metric.Kind == MetricKinds.Revenue;
        var analysis = x.Analysis;
        var empty = new VariantRow(null, 0, 0, 0, null);
        var control = byKey.GetValueOrDefault(x.ControlVariant) ?? empty;
        var controlValue = revenue ? control.Mean : control.Persons == 0 ? 0 : (double)control.Converted / control.Persons;
        var controlNormal = revenue ? ExperimentBayes.Normal(control.Persons, control.Mean, control.Variance) : null;
        var variantRows = x.Variants.Select(v => byKey.GetValueOrDefault(v.Key) ?? empty).ToList();
        var comparisons = variantRows.Select((row, i) => x.Variants[i].Key == x.ControlVariant
            ? null
            : Compare(analysis, revenue, control, row, controlValue, controlNormal)).ToList();
        double?[] best = revenue
            ? ExperimentBayes.NormalProbabilityToBeBest(variantRows.Select(row => ExperimentBayes.Normal(row.Persons, row.Mean, row.Variance)).ToList())
            : ExperimentBayes.ProbabilityToBeBest(variantRows.Select(row =>
            {
                var posterior = ExperimentBayes.Beta(row.Converted, row.Persons);
                return (posterior.A, posterior.B);
            }).ToList()).Select(v => (double?)v).ToArray();

        var variants = x.Variants.Select((v, i) =>
        {
            var row = variantRows[i];
            var isControl = v.Key == x.ControlVariant;
            var mean = revenue ? row.Mean : row.Persons == 0 ? 0 : (double)row.Converted / row.Persons;
            double? sd = revenue && row.Variance is { } var ? Math.Sqrt(Math.Max(0, var)) : null;
            return new ExperimentVariantResult(v.Key, v.Percentage, isControl, row.Persons, row.Converted, mean, sd, comparisons[i], best[i]);
        }).ToList();
        variants = AdjustVariants(variants, analysis.Correction ?? ExperimentCorrections.None);

        var srm = ExperimentStats.SampleRatioMismatch(x.Variants.Select(v => ((byKey.GetValueOrDefault(v.Key) ?? empty).Persons, v.Percentage)).ToList());
        var test = revenue ? "welch_t" : "two_proportion_z";
        if (analysis.Mode == ExperimentModes.Sequential) test += "_sequential";
        return new ExperimentResults(x.Id, x.Metric.Kind ?? MetricKinds.Conversion, analysis, test, x.ControlVariant,
            from, to, variants, excluded, srm is null ? null : new ExperimentSrm(srm.ChiSquare, srm.PValue, srm.Mismatch, ExperimentStats.SrmAlpha),
            "", [], [], 0, baseCurrency);
    }

    static ExperimentComparison? Compare(ExperimentAnalysis analysis, bool revenue, VariantRow control, VariantRow row, double controlValue,
        ExperimentBayes.NormalPosterior? controlNormal)
    {
        Comparison? c;
        if (revenue)
            c = control.Persons >= 2 && row.Persons >= 2
                ? ExperimentStats.Welch(control.Persons, control.Mean, Math.Max(0, control.Variance ?? 0), row.Persons, row.Mean, Math.Max(0, row.Variance ?? 0))
                : null;
        else
            c = control.Persons > 0 && row.Persons > 0 ? ExperimentStats.TwoProportion(control.Persons, control.Converted, row.Persons, row.Converted) : null;
        if (c is null) return null;

        var p = c.PValue;
        var differenceLow = c.DifferenceLow;
        var differenceHigh = c.DifferenceHigh;
        var relativeLow = c.RelativeLow;
        var relativeHigh = c.RelativeHigh;
        if (analysis.Mode == ExperimentModes.Sequential)
        {
            var sequential = ExperimentStats.Sequential(c.Difference, c.StandardError, controlValue, analysis.MinimumEffect ?? ExperimentRules.DefaultMinimumEffect, !revenue);
            p = sequential.PValue;
            if (sequential.Radius is { } radius && c.StandardError is { } se && se > 0)
            {
                differenceLow = c.Difference - radius;
                differenceHigh = c.Difference + radius;
                if (c.RelativeLift is { } lift && c.RelativeLow is { } low && c.RelativeHigh is { } high)
                {
                    var factor = radius / (Distributions.Z975 * se);
                    relativeLow = lift - (lift - low) * factor;
                    relativeHigh = lift + (high - lift) * factor;
                }
                else
                {
                    relativeLow = null;
                    relativeHigh = null;
                }
            }
            else
            {
                differenceLow = null;
                differenceHigh = null;
                relativeLow = null;
                relativeHigh = null;
            }
        }

        double? probabilityToBeat = null;
        double? credibleLow = null;
        double? credibleHigh = null;
        if (revenue)
        {
            var variantNormal = ExperimentBayes.Normal(row.Persons, row.Mean, row.Variance);
            if (controlNormal is { } cn && variantNormal is { } vn)
            {
                probabilityToBeat = ExperimentBayes.NormalProbabilityToBeat(cn, vn);
                if (ExperimentBayes.NormalCredibleDifference(cn, vn) is { } interval)
                {
                    credibleLow = interval.Low;
                    credibleHigh = interval.High;
                }
            }
        }
        else
        {
            var controlBeta = ExperimentBayes.Beta(control.Converted, control.Persons);
            var variantBeta = ExperimentBayes.Beta(row.Converted, row.Persons);
            probabilityToBeat = ExperimentBayes.ProbabilityToBeat(controlBeta.A, controlBeta.B, variantBeta.A, variantBeta.B);
            var interval = ExperimentBayes.CredibleDifference(controlBeta.A, controlBeta.B, variantBeta.A, variantBeta.B);
            credibleLow = interval.Low;
            credibleHigh = interval.High;
        }

        return new ExperimentComparison(c.Difference, differenceLow, differenceHigh, c.RelativeLift, relativeLow, relativeHigh,
            c.Statistic, p, c.DegreesOfFreedom, p, probabilityToBeat, credibleLow, credibleHigh, p is { } pv && pv < ExperimentStats.Alpha);
    }

    static List<ExperimentVariantResult> AdjustVariants(List<ExperimentVariantResult> variants, string correction)
    {
        var adjusted = ExperimentStats.Adjust(variants.Select(v => v.Comparison?.PValue).ToList(), correction);
        return variants.Select((v, i) => v.Comparison is null ? v : v with
        {
            Comparison = v.Comparison with
            {
                AdjustedPValue = adjusted[i],
                Significant = (adjusted[i] ?? v.Comparison.PValue) is { } p && p < ExperimentStats.Alpha,
            },
        }).ToList();
    }

    static List<ExperimentMetricResults> AdjustAcrossMetrics(List<ExperimentMetricResults> results, string correction)
    {
        if (correction == ExperimentCorrections.None) return results;
        var pValues = results.SelectMany(r => r.Variants.Select(v => v.Comparison?.PValue)).ToList();
        var adjusted = ExperimentStats.Adjust(pValues, correction);
        var index = 0;
        return results.Select(r => r with
        {
            Variants = r.Variants.Select(v =>
            {
                var value = adjusted[index++];
                return v.Comparison is null ? v : v with
                {
                    Comparison = v.Comparison with
                    {
                        AdjustedPValue = value,
                        Significant = (value ?? v.Comparison.PValue) is { } p && p < ExperimentStats.Alpha,
                    },
                };
            }).ToList(),
        }).ToList();
    }
}
