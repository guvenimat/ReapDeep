namespace ReapDeep.Analytics.Sql;

public static class FunnelSql
{
    public const string Dropped = "dropped";
    public const string Converted = "converted";
    const string KeepProjections = " LIMIT 9223372036854775807";

    static List<string> Conditions(SqlBuilder b, IReadOnlyList<FunnelStep> steps)
    {
        var conds = steps.Select(st =>
        {
            var parts = new List<string> { SqlFragments.EventIs(b, st.Event, st.Events) };
            parts.AddRange(st.Filters?.Select(b.Condition) ?? []);
            return "(" + string.Join(" AND ", parts) + ")";
        }).ToList();
        var all = steps.SelectMany(st => st.Events is { Count: > 0 } events ? events : [st.Event]).Distinct();
        b.Where($"e.event IN ({string.Join(", ", all.Select(e => b.P(e)))})");
        return conds;
    }

    static string Actor(SqlBuilder b, string? groupType, double sampling)
    {
        if (groupType is null) return Sample(b, $"xx_hash3_64({b.Person()})", sampling);
        var key = ColumnMapper.GroupKey(b, groupType);
        if (sampling < 1) b.Where($"abs(xx_hash3_64({key})) % 10000 < {(int)Math.Round(sampling * 10000)}");
        return key;
    }

    static string Sample(SqlBuilder b, string person, double sampling)
    {
        if (sampling < 1) b.Where($"abs({person}) % 10000 < {(int)Math.Round(sampling * 10000)}");
        return person;
    }

    public static SqlQuery Times(SqlBuilder b, IReadOnlyList<FunnelStep> steps, long windowSeconds, double sampling, string? groupType = null)
    {
        var conds = Conditions(b, steps);
        var person = Actor(b, groupType, sampling);
        const string ts = "unix_timestamp(e.timestamp)";
        var arrays = string.Join(", ", conds.Skip(1).Select((c, k) => $"array_agg(IF({c}, {ts}, NULL)) AS a{k + 2}"));
        var sql = b.Select($"{person} AS person, MIN(IF({conds[0]}, {ts}, NULL)) AS t1, {arrays}", groupBy: "1") + KeepProjections;
        for (var k = 2; k <= steps.Count; k++)
        {
            var keep = Enumerable.Range(1, k - 1).Select(j => $"x.t{j}").Concat(Enumerable.Range(k + 1, steps.Count - k).Select(j => $"x.a{j}"));
            sql = $"SELECT {string.Join(", ", keep)}, " +
                  $"array_min(array_filter(v -> v >= x.t{k - 1} AND v <= x.t1 + {windowSeconds}, x.a{k})) AS t{k} FROM ({sql}) x WHERE x.t1 IS NOT NULL{KeepProjections}";
        }
        var stats = string.Join(", ", Enumerable.Range(2, steps.Count - 1).Select(k =>
            $"COUNT(t{k}), AVG(t{k} - t{k - 1}), percentile_approx(t{k} - t{k - 1}, 0.5)"));
        return b.Build($"SELECT {stats}, AVG(t{steps.Count} - t1), percentile_approx(t{steps.Count} - t1, 0.5) FROM ({sql}) f");
    }

    public static SqlQuery Persons(SqlBuilder b, IReadOnlyList<FunnelStep> steps, long windowSeconds, int step, string kind, int limit)
    {
        var conds = Conditions(b, steps);
        var inner = b.Select($"{b.Person()} AS person, window_funnel({windowSeconds}, e.timestamp, 0, [{string.Join(", ", conds)}]) AS lvl", groupBy: "1");
        var match = kind == Dropped ? $"lvl = {step}" : $"lvl >= {step}";
        return b.Build($"SELECT person, COUNT(*) OVER () AS total FROM ({inner}) f WHERE {match} ORDER BY person LIMIT {limit}");
    }

    public const int MinCorrelationPersons = 3;
    public const double MinOddsRatio = 1.25;

    public static SqlQuery Correlation(SqlBuilder b, IReadOnlyList<FunnelStep> steps, long windowSeconds, int limit, double sampling)
    {
        var conds = steps.Select(st =>
        {
            var parts = new List<string> { SqlFragments.EventIs(b, st.Event, st.Events) };
            parts.AddRange(st.Filters?.Select(b.Condition) ?? []);
            return "(" + string.Join(" AND ", parts) + ")";
        }).ToList();
        var stepEvents = steps.SelectMany(st => st.Events is { Count: > 0 } events ? events : [st.Event]).Distinct().Select(e => b.P(e));
        var other = $"e.event NOT IN ({string.Join(", ", stepEvents)})";
        var person = Sample(b, $"xx_hash3_64({b.Person()})", sampling);
        var inner = b.Select($"{person} AS person, window_funnel({windowSeconds}, e.timestamp, 0, [{string.Join(", ", conds)}]) AS lvl, " +
                             $"array_distinct(array_agg(IF({other}, e.event, NULL))) AS evs", groupBy: "1");
        return b.Build(
            $"WITH p AS (SELECT person, IF(lvl >= {steps.Count}, 1, 0) AS ok, evs FROM ({inner}) x WHERE lvl > 0), " +
            "t AS (SELECT SUM(ok) AS s, SUM(1 - ok) AS f FROM p), " +
            "u AS (SELECT p.ok, u.ev FROM p, unnest(p.evs) AS u(ev) WHERE u.ev IS NOT NULL) " +
            "SELECT u.ev, SUM(u.ok) AS sw, SUM(1 - u.ok) AS fw, MAX(t.s) AS s, MAX(t.f) AS f FROM u CROSS JOIN t GROUP BY u.ev " +
            $"HAVING COUNT(*) >= {MinCorrelationPersons} ORDER BY COUNT(*) DESC, u.ev LIMIT {limit}");
    }

    public static double OddsRatio(long convertedWith, long convertedTotal, long droppedWith, long droppedTotal) =>
        ((convertedWith + 1.0) / (convertedTotal - convertedWith + 1.0)) / ((droppedWith + 1.0) / (droppedTotal - droppedWith + 1.0));

    public static SqlQuery PropertyCorrelation(SqlBuilder b, IReadOnlyList<FunnelStep> steps, long windowSeconds, string eventName, string property, int limit,
        double sampling)
    {
        var conds = steps.Select(st =>
        {
            var parts = new List<string> { SqlFragments.EventIs(b, st.Event, st.Events) };
            parts.AddRange(st.Filters?.Select(b.Condition) ?? []);
            return "(" + string.Join(" AND ", parts) + ")";
        }).ToList();
        var scanned = steps.SelectMany(st => st.Events is { Count: > 0 } events ? events : [st.Event]).Append(eventName).Distinct().ToList();
        b.Where($"e.event IN ({string.Join(", ", scanned.Select(b.P))})");
        var value = $"CAST({ColumnMapper.Expression(b, "event", property)} AS VARCHAR)";
        var person = Sample(b, $"xx_hash3_64({b.Person()})", sampling);
        var inner = b.Select($"{person} AS person, window_funnel({windowSeconds}, e.timestamp, 0, [{string.Join(", ", conds)}]) AS lvl, " +
                             $"min_by({value}, IF(e.event = {b.P(eventName)}, e.timestamp, NULL)) AS value", groupBy: "1");
        return b.Build(
            $"WITH p AS (SELECT person, IF(lvl >= {steps.Count}, 1, 0) AS ok, value FROM ({inner}) x WHERE lvl > 0 AND value IS NOT NULL), " +
            "t AS (SELECT SUM(ok) AS s, SUM(1 - ok) AS f FROM p) " +
            "SELECT value, SUM(ok) AS cw, SUM(1 - ok) AS dw, MAX(t.s) AS s, MAX(t.f) AS f FROM p CROSS JOIN t GROUP BY value " +
            $"HAVING COUNT(*) >= {MinCorrelationPersons} ORDER BY COUNT(*) DESC, value LIMIT {limit}");
    }

    public static SqlQuery Build(SqlBuilder b, IReadOnlyList<FunnelStep> steps, long windowSeconds, Breakdown? bd, double sampling,
        string? groupType = null)
    {
        var conds = Conditions(b, steps);
        var person = Actor(b, groupType, sampling);

        var bdSelect = bd is null ? "" : $", min_by({SqlFragments.BreakdownValue(b, bd)}, IF({conds[0]}, e.timestamp, NULL)) AS bd";

        var inner = b.Select($"{person} AS person{bdSelect}, window_funnel({windowSeconds}, e.timestamp, 0, [{string.Join(", ", conds)}]) AS lvl",
            groupBy: "1");
        var counts = string.Join(", ", steps.Select((_, i) => $"SUM(IF(lvl >= {i + 1}, 1, 0)) AS s{i + 1}"));

        var where = groupType is null ? "lvl > 0" : "lvl > 0 AND person IS NOT NULL";
        return b.Build(bd is null
            ? $"SELECT NULL AS bd, {counts} FROM ({inner}) f WHERE {where}"
            : $"SELECT bd, {counts} FROM ({inner}) f WHERE {where} GROUP BY bd ORDER BY s1 DESC LIMIT {SqlFragments.Limit(bd)}");
    }
}
