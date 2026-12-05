using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Sql;

namespace ReapDeep.UnitTests;

public class RootCauseSqlTests
{
    const long Project = 42;
    static readonly DateTime From = new(2026, 12, 5, 11, 0, 0, DateTimeKind.Utc);
    static readonly DateTime To = new(2026, 12, 5, 13, 0, 0, DateTimeKind.Utc);
    static readonly DateTime Split = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
    static readonly IReadOnlyDictionary<long, CohortRef> NoCohorts = new Dictionary<long, CohortRef>();

    static SqlBuilder Builder() => new(Project, From, To);
    static JsonElement Json(string raw) => JsonDocument.Parse(raw).RootElement.Clone();

    static SqlQuery Segments(Series series, string metric, bool dedup = false, Breakdown? dimension = null,
        IReadOnlyList<Filter>? filters = null) =>
        RootCauseSql.Segments(Builder, series, metric, dedup, dimension ?? new Breakdown("event", "$browser", null), Split, filters, NoCohorts);

    [Fact]
    public void Segments_keep_tenant_and_time_filters_as_parameters()
    {
        var query = Segments(new Series("$pageview", "total"), "total");

        Assert.Contains("e.project_id = @p0", query.Sql);
        Assert.Contains("e.timestamp >= @p1", query.Sql);
        Assert.Contains("e.timestamp < @p2", query.Sql);
        Assert.Equal(Project, query.Parameters[0].Value);
        Assert.Equal(From, query.Parameters[1].Value);
        Assert.Equal(To, query.Parameters[2].Value);
    }

    [Fact]
    public void The_split_is_a_parameter_not_a_literal()
    {
        var query = Segments(new Series("$pageview", "total"), "total");

        Assert.Contains(query.Parameters, p => Equals(p.Value, Split));
        Assert.DoesNotContain("2026-12-05 12:00:00", query.Sql);
    }

    [Fact]
    public void Unique_users_uses_the_left_join_and_coalesce_person()
    {
        var query = Segments(new Series("$pageview", "unique_users"), "unique_users");

        Assert.Contains("LEFT JOIN analytics.person_distinct_ids pdi", query.Sql);
        Assert.Contains("COALESCE(pdi.person_id, e.distinct_id)", query.Sql);
        Assert.DoesNotContain("INNER JOIN", query.Sql);
    }

    [Fact]
    public void Person_scope_dimensions_join_persons_and_use_json_properties()
    {
        var query = Segments(new Series("$pageview", "total"), "total", dimension: new Breakdown("person", "plan", null));

        Assert.Contains("LEFT JOIN analytics.persons p", query.Sql);
        Assert.Contains("get_json_string(p.properties, @p", query.Sql);
        Assert.Contains(query.Parameters, p => p.Value as string == "$.\"plan\"");
    }

    [Fact]
    public void Event_predicate_and_saved_filters_are_applied()
    {
        var filters = new[] { new Filter("event", "$browser", "eq", Json("\"Chrome\"")) };
        var query = Segments(new Series("purchase", "total", null, null, ["buy", "order"]), "total", filters: filters);

        Assert.Contains("e.event IN (@p", query.Sql);
        Assert.Contains("e.browser = @p", query.Sql);
        Assert.DoesNotContain("Chrome", query.Sql);
        Assert.Contains(query.Parameters, p => p.Value as string == "Chrome");
    }

    [Fact]
    public void Total_deduplicate_uses_event_id_hash()
    {
        var query = Segments(new Series("$pageview", "total"), "total", dedup: true);

        Assert.Contains("xx_hash3_64(e.event_id)", query.Sql);
        Assert.Contains("COUNT(DISTINCT", query.Sql);
    }

    [Fact]
    public void Sum_filters_null_properties_before_aggregating()
    {
        var query = Segments(new Series("purchase", "sum", "amount"), "sum");

        Assert.Contains("CAST(get_json_string(e.properties, @p", query.Sql);
        Assert.Contains("WHERE x.v IS NOT NULL", query.Sql);
        Assert.Contains("AS DOUBLE", query.Sql);
        Assert.Contains(query.Parameters, p => p.Value as string == "$.\"amount\"");
    }

    [Fact]
    public void Segment_query_orders_by_absolute_delta_and_limits_to_20()
    {
        var query = Segments(new Series("$pageview", "total"), "total");

        Assert.Contains("ORDER BY ABS(cur - base) DESC, bd", query.Sql);
        Assert.Contains("LIMIT 20", query.Sql);
    }

    [Fact]
    public void Totals_use_the_same_expressions_without_grouping()
    {
        var query = RootCauseSql.Totals(Builder, new Series("$pageview", "unique_users"), "unique_users", false, Split, null, NoCohorts);

        Assert.Contains("COUNT(DISTINCT IF(", query.Sql);
        Assert.DoesNotContain("GROUP BY", query.Sql);
        Assert.Contains("LEFT JOIN analytics.person_distinct_ids pdi", query.Sql);
    }
}
