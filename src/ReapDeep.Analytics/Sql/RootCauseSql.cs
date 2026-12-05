namespace ReapDeep.Analytics.Sql;

public sealed record RootCauseTotalRow(double Current, double Baseline);
public sealed record RootCauseSegmentRow(string Value, double Current, double Baseline);

public static class RootCauseSql
{
    public const int SegmentLimit = 20;

    public static SqlQuery Segments(Func<SqlBuilder> builder, Series series, string metric, bool deduplicate, Breakdown dimension,
        DateTime splitUtc, IReadOnlyList<Filter>? filters, IReadOnlyDictionary<long, CohortRef> cohorts)
    {
        var b = builder();
        Apply(b, series, filters, cohorts);
        var split = b.P(splitUtc);
        var bd = SqlFragments.BreakdownValue(b, new Breakdown(dimension.Scope, dimension.Property, null));

        if (metric == "sum")
        {
            var value = $"CAST({ColumnMapper.Expression(b, "event", series.Property ?? "")} AS DOUBLE)";
            var inner = b.Select($"e.timestamp AS ts, {bd} AS bd, {value} AS v");
            return b.Build($"SELECT x.bd, {Sum("x.ts", "x.v", split)} AS cur, {SumBaseline("x.ts", "x.v", split)} AS base " +
                           $"FROM ({inner}) x WHERE x.v IS NOT NULL GROUP BY x.bd ORDER BY ABS(cur - base) DESC, x.bd LIMIT {SegmentLimit}");
        }

        var current = metric == "unique_users" ? Unique(b, split) : Total(split, deduplicate);
        var baseline = metric == "unique_users" ? UniqueBaseline(b, split) : TotalBaseline(split, deduplicate);
        return b.Build(b.Select($"{bd} AS bd, {current} AS cur, {baseline} AS base",
            groupBy: "bd", orderBy: "ABS(cur - base) DESC, bd", limit: SegmentLimit));
    }

    public static SqlQuery Totals(Func<SqlBuilder> builder, Series series, string metric, bool deduplicate, DateTime splitUtc,
        IReadOnlyList<Filter>? filters, IReadOnlyDictionary<long, CohortRef> cohorts)
    {
        var b = builder();
        Apply(b, series, filters, cohorts);
        var split = b.P(splitUtc);

        if (metric == "sum")
        {
            var value = $"CAST({ColumnMapper.Expression(b, "event", series.Property ?? "")} AS DOUBLE)";
            var inner = b.Select($"e.timestamp AS ts, {value} AS v");
            return b.Build($"SELECT {Sum("x.ts", "x.v", split)} AS cur, {SumBaseline("x.ts", "x.v", split)} AS base " +
                           $"FROM ({inner}) x WHERE x.v IS NOT NULL");
        }

        var current = metric == "unique_users" ? Unique(b, split) : Total(split, deduplicate);
        var baseline = metric == "unique_users" ? UniqueBaseline(b, split) : TotalBaseline(split, deduplicate);
        return b.Build(b.Select($"{current} AS cur, {baseline} AS base"));
    }

    static void Apply(SqlBuilder b, Series series, IReadOnlyList<Filter>? filters, IReadOnlyDictionary<long, CohortRef> cohorts)
    {
        b.AddFilters(filters, cohorts);
        b.Where(SqlFragments.EventIs(b, series.Event, series.Events));
    }

    static string Total(string split, bool deduplicate) =>
        deduplicate ? $"COUNT(DISTINCT IF(e.timestamp >= {split}, xx_hash3_64(e.event_id), NULL))"
            : $"SUM(IF(e.timestamp >= {split}, 1, 0))";

    static string TotalBaseline(string split, bool deduplicate) =>
        deduplicate ? $"COUNT(DISTINCT IF(e.timestamp < {split}, xx_hash3_64(e.event_id), NULL))"
            : $"SUM(IF(e.timestamp < {split}, 1, 0))";

    static string Unique(SqlBuilder b, string split)
    {
        var person = b.Person();
        return $"COUNT(DISTINCT IF(e.timestamp >= {split}, {person}, NULL))";
    }

    static string UniqueBaseline(SqlBuilder b, string split)
    {
        var person = b.Person();
        return $"COUNT(DISTINCT IF(e.timestamp < {split}, {person}, NULL))";
    }

    static string Sum(string ts, string value, string split) => $"SUM(IF({ts} >= {split}, {value}, 0))";
    static string SumBaseline(string ts, string value, string split) => $"SUM(IF({ts} < {split}, {value}, 0))";
}
