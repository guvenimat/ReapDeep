using ReapDeep.Analytics.Experiments;

namespace ReapDeep.Analytics.Sql;

public static class ExperimentSql
{
    public const string ExposureEvent = "$feature_flag_called";
    public const string FlagProperty = "$feature_flag";
    public const string ResponseProperty = "$feature_flag_response";
    static readonly string[] NotVariants = ["true", "false"];
    const string Joined = "FROM base m LEFT JOIN exposures x ON x.person = m.person WHERE m.variant IS NULL AND x.first_ts IS NOT NULL AND m.ts >= x.first_ts";
    const string Exposures = "exposures AS (SELECT person, MIN(ts) AS first_ts, MIN(variant) AS variant, COUNT(DISTINCT variant) AS variants FROM base WHERE variant IS NOT NULL GROUP BY person)";

    public static SqlQuery Build(SqlBuilder b, string flagKey, IReadOnlyList<string> variants, ExperimentMetric metric,
        CurrencyConversion? conversion = null)
    {
        var rows = BaseRows(b, flagKey, variants, metric, conversion);
        return b.Build(
            $"WITH base AS ({rows}), " +
            $"{Exposures}, " +
            $"outcomes AS ({Outcomes(b, metric)}) " +
            $"SELECT {(conversion is null ? "" : CurrencySql.LowCardinalityOffHint)}IF(x.variants = 1, x.variant, NULL) AS variant, COUNT(*) AS persons, SUM(IF(o.value > 0, 1, 0)) AS converted, " +
            "AVG(COALESCE(o.value, 0)) AS mean, VAR_SAMP(COALESCE(o.value, 0)) AS variance " +
            "FROM exposures x LEFT JOIN outcomes o ON o.person = x.person GROUP BY 1");
    }

    public static SqlQuery Series(SqlBuilder b, string flagKey, IReadOnlyList<string> variants, ExperimentMetric metric, string interval,
        TimeRange range, string timeZone, CurrencyConversion? conversion = null)
    {
        var rows = BaseRows(b, flagKey, variants, metric, conversion);
        var bucket = SqlFragments.Bucket(b, interval, range, timeZone, "x.first_ts");
        var outcome = metric.Kind == MetricKinds.Revenue ? "SUM(COALESCE(o.value, 0))" : "SUM(IF(o.value > 0, 1, 0))";
        return b.Build(
            $"WITH base AS ({rows}), " +
            $"{Exposures}, " +
            $"outcomes AS ({Outcomes(b, metric)}) " +
            $"SELECT {(conversion is null ? "" : CurrencySql.LowCardinalityOffHint)}IF(x.variants = 1, x.variant, NULL) AS variant, {bucket} AS bucket, COUNT(*) AS persons, {outcome} AS outcome " +
            "FROM exposures x LEFT JOIN outcomes o ON o.person = x.person WHERE x.variants = 1 GROUP BY 1, 2 ORDER BY 2, 1");
    }

    static string BaseRows(SqlBuilder b, string flagKey, IReadOnlyList<string> variants, ExperimentMetric metric, CurrencyConversion? conversion)
    {
        var keys = variants.Where(v => !NotVariants.Contains(v)).Distinct().ToList();
        Ensure.That(keys.Count > 0, QueryErrors.FlagWithoutVariants);
        var events = metric.Kind == MetricKinds.Funnel ? metric.Steps!.Distinct().ToList() : [metric.Event!];

        var response = ColumnMapper.Expression(b, "event", ResponseProperty);
        var exposure = $"e.event = {b.P(ExposureEvent)} AND {ColumnMapper.Expression(b, "event", FlagProperty)} = {b.P(flagKey)} " +
                       $"AND {response} IN ({string.Join(", ", keys.Select(k => b.P(k)))})";
        var goal = $"e.event IN ({string.Join(", ", events.Select(e => b.P(e)))})";
        var filters = (metric.Filters ?? []).Select(b.Condition).ToList();
        var person = b.Person();
        var amount = metric.Kind == MetricKinds.Revenue ? $"CAST({ColumnMapper.Expression(b, "event", metric.Property!)} AS DOUBLE)" : "NULL";
        if (metric.Kind == MetricKinds.Revenue && conversion is not null) amount = $"({amount} * {CurrencySql.Factor(b, conversion)})";
        var select = $"{(conversion is null ? "" : CurrencySql.LowCardinalityOffHint)}{person} AS person, e.timestamp AS ts, e.event AS event, " +
                     $"IF({exposure}, {response}, NULL) AS variant, {amount} AS amount";
        if (filters.Count == 0)
        {
            b.Where($"(({exposure}) OR {goal})");
            return b.Select(select);
        }

        var from = $"FROM analytics.events e{b.PersonJoins("e")}";
        var where = b.WhereClause();
        return $"SELECT {select} {from} WHERE {where} AND ({exposure}) UNION ALL SELECT {select} {from} WHERE {where} AND ({string.Join(" AND ", filters.Prepend(goal))})";
    }

    static string Outcomes(SqlBuilder b, ExperimentMetric metric)
    {
        var window = metric.Kind != MetricKinds.Funnel && metric.WindowSeconds is { } w ? $" AND m.ts <= seconds_add(x.first_ts, {w})" : "";
        return metric.Kind switch
        {
            MetricKinds.Revenue => $"SELECT m.person, SUM(m.amount) AS value {Joined}{window} GROUP BY m.person",
            MetricKinds.Funnel =>
                $"SELECT f.person, IF(f.lvl >= {metric.Steps!.Count}, 1, 0) AS value FROM (SELECT m.person, " +
                $"window_funnel({metric.WindowSeconds ?? ExperimentRules.DefaultFunnelWindowSeconds}, m.ts, 0, [{string.Join(", ", metric.Steps.Select(s => $"m.event = {b.P(s)}"))}]) AS lvl " +
                $"{Joined} GROUP BY m.person) f",
            _ => $"SELECT m.person, 1 AS value {Joined}{window} GROUP BY m.person",
        };
    }
}
