using ReapDeep.Analytics.Experiments;

namespace ReapDeep.Analytics.RootCause;

public sealed record RootCauseResult(
    string Metric, string Window, DateTime CurrentFrom, DateTime CurrentTo,
    DateTime BaselineFrom, DateTime BaselineTo,
    double CurrentTotal, double BaselineTotal, double Delta, double? ChangePct,
    int SegmentsTested,
    List<RootCauseDimensionResult> Dimensions,
    List<RootCauseTopSegment> TopSegments);

public sealed record RootCauseDimensionResult(
    string Scope, string Property, double Explained, List<RootCauseSegment> Segments);

public sealed record RootCauseSegment(
    string Value, double Current, double Baseline, double Delta,
    double? Contribution, double? ShareCurrent, double? ShareBaseline, double? PValue);

public sealed record RootCauseTopSegment(
    string Scope, string Property, string Value, double Current, double Baseline, double Delta,
    double? Contribution, double? ShareCurrent, double? ShareBaseline,
    double? PValue, bool Significant);

public sealed record RootCausePoint(string Value, double Current, double Baseline);

public sealed record RootCauseDimensionInput(string Scope, string Property, IReadOnlyList<RootCausePoint> Rows);

public static class RootCauseStats
{
    public const int SegmentLimitPerDimension = 5;
    public const int TopSegmentLimit = 5;
    public const int MinTopSegmentSize = 5;

    public static RootCauseResult Compute(
        string metric, string window,
        DateTime currentFrom, DateTime currentTo,
        DateTime baselineFrom, DateTime baselineTo,
        double currentTotal, double baselineTotal,
        IReadOnlyList<RootCauseDimensionInput> dimensions)
    {
        var delta = currentTotal - baselineTotal;
        var changePct = baselineTotal != 0 ? delta / baselineTotal * 100 : (double?)null;
        var segmentsTested = dimensions.Sum(d => d.Rows.Count);
        var significantThreshold = segmentsTested > 0 ? 0.05 / segmentsTested : 0;

        double? Contribution(double segmentDelta) => delta != 0 ? segmentDelta / delta : null;
        double? Share(double value, double total) => total != 0 ? value / total : null;
        double? PValue(double current, double baseline)
        {
            if (metric is not ("total" or "unique_users") || currentTotal <= 0 || baselineTotal <= 0) return null;
            if (current < 0 || baseline < 0 || current > currentTotal || baseline > baselineTotal) return null;
            return ExperimentStats.TwoProportion((long)Math.Round(baselineTotal), (long)Math.Round(baseline),
                (long)Math.Round(currentTotal), (long)Math.Round(current)).PValue;
        }

        var all = new List<(string Scope, string Property, RootCauseSegment Segment)>();
        var results = new List<RootCauseDimensionResult>();
        foreach (var dimension in dimensions)
        {
            var rows = dimension.Rows
                .Select(r =>
                {
                    var segmentDelta = r.Current - r.Baseline;
                    return new RootCauseSegment(r.Value, r.Current, r.Baseline, segmentDelta,
                        Contribution(segmentDelta), Share(r.Current, currentTotal), Share(r.Baseline, baselineTotal),
                        PValue(r.Current, r.Baseline));
                })
                .OrderByDescending(s => Math.Abs(s.Delta))
                .ThenBy(s => s.Value, StringComparer.Ordinal)
                .Take(SegmentLimitPerDimension)
                .ToList();

            foreach (var segment in rows)
                all.Add((dimension.Scope, dimension.Property, segment));

            var explained = delta == 0
                ? 0
                : rows.Where(s => delta > 0 ? s.Delta > 0 : s.Delta < 0)
                    .Select(s => s.Contribution)
                    .Where(c => c.HasValue)
                    .Select(c => c!.Value)
                    .DefaultIfEmpty(0)
                    .Max();
            results.Add(new RootCauseDimensionResult(dimension.Scope, dimension.Property, explained, rows));
        }

        var top = delta == 0
            ? []
            : all
                .Where(x => delta > 0 ? x.Segment.Delta > 0 : x.Segment.Delta < 0)
                .Where(x => x.Segment.Current + x.Segment.Baseline >= MinTopSegmentSize)
                .OrderByDescending(x => x.Segment.Contribution)
                .ThenBy(x => x.Scope, StringComparer.Ordinal)
                .ThenBy(x => x.Property, StringComparer.Ordinal)
                .ThenBy(x => x.Segment.Value, StringComparer.Ordinal)
                .Take(TopSegmentLimit)
                .Select(x => new RootCauseTopSegment(x.Scope, x.Property, x.Segment.Value,
                    x.Segment.Current, x.Segment.Baseline, x.Segment.Delta,
                    x.Segment.Contribution, x.Segment.ShareCurrent, x.Segment.ShareBaseline,
                    x.Segment.PValue, x.Segment.PValue is { } p && p < significantThreshold))
                .ToList();

        var ordered = results
            .OrderByDescending(d => d.Explained)
            .ThenBy(d => d.Scope, StringComparer.Ordinal)
            .ThenBy(d => d.Property, StringComparer.Ordinal)
            .ToList();

        return new RootCauseResult(metric, window, currentFrom, currentTo, baselineFrom, baselineTo,
            currentTotal, baselineTotal, delta, changePct, segmentsTested, ordered, top);
    }
}
