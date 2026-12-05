using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Sql;

namespace ReapDeep.UnitTests;

public class HeatmapSqlTests
{
    const long Project = 42;
    static readonly DateTime From = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
    static readonly DateTime To = new(2026, 10, 8, 0, 0, 0, DateTimeKind.Utc);

    static HeatmapSql.Plan Plan(string? pathname = "/pricing", string eventName = "$autocapture", string viewport = "all",
        IReadOnlyList<Filter>? filters = null) =>
        HeatmapSql.Build(Project, From, To, pathname, eventName, viewport, filters);

    static Filter EventFilter(string property, string value) =>
        new("event", property, "eq", JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement.Clone());

    [Fact]
    public void Every_query_keeps_the_project_and_time_filters_as_parameters()
    {
        var plan = Plan();
        foreach (var query in new[] { plan.Points!, plan.Elements!, plan.Pages })
        {
            Assert.Contains("e.project_id = @p0 AND e.timestamp >= @p1 AND e.timestamp < @p2", query.Sql);
            Assert.Equal(Project, query.Parameters[0].Value);
            Assert.Equal(From, query.Parameters[1].Value);
            Assert.Equal(To, query.Parameters[2].Value);
        }
    }

    [Fact]
    public void Points_bin_x_to_49_and_drop_y_at_twenty_thousand()
    {
        var q = Plan().Points!;
        Assert.Contains("LEAST(GREATEST(CAST(FLOOR(", q.Sql);
        Assert.Contains("* 50) AS INT), 0), 49)", q.Sql);
        Assert.Contains("WHERE y >= 0 AND y < 20000", q.Sql);
        Assert.Contains("LIMIT 5000", q.Sql);
    }

    [Fact]
    public void Points_only_include_click_rows_for_autocapture()
    {
        var q = Plan().Points!;
        var eventType = Assert.Single(q.Parameters, p => Equals(p.Value, "$.\"$event_type\"")).Name;
        var click = Assert.Single(q.Parameters, p => Equals(p.Value, "click")).Name;
        Assert.Contains($"get_json_string(e.properties, {eventType}) = {click}", q.Sql);
        Assert.Contains(q.Parameters, p => Equals(p.Value, "$autocapture"));
        Assert.DoesNotContain("'/pricing'", q.Sql);
    }

    [Fact]
    public void Rageclick_mode_does_not_require_event_type()
    {
        var q = Plan(eventName: "$rageclick").Points!;
        Assert.Contains(q.Parameters, p => Equals(p.Value, "$rageclick"));
        Assert.DoesNotContain(q.Sql, "click");
    }

    [Theory]
    [InlineData("desktop", ">= 1024")]
    [InlineData("tablet", ">= 768 AND")]
    [InlineData("mobile", "< 768")]
    public void Viewport_filters_use_the_parameterized_width(string viewport, string expected)
    {
        var q = Plan(viewport: viewport).Points!;
        Assert.Contains(expected, q.Sql);
        Assert.Contains(q.Parameters, p => Equals(p.Value, "$.\"$viewport_width\""));
    }

    [Fact]
    public void Elements_use_one_left_join_and_distinct_person_visitors()
    {
        var q = Plan().Elements!;
        Assert.Contains("COALESCE(pdi.person_id, e.distinct_id)", q.Sql);
        Assert.Contains("LEFT JOIN analytics.person_distinct_ids pdi", q.Sql);
        Assert.DoesNotContain("INNER JOIN", q.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(q.Sql, "person_distinct_ids"));
        Assert.Contains("COUNT(DISTINCT", q.Sql);
        Assert.Contains("LIMIT 20", q.Sql);
    }

    [Fact]
    public void Pages_ignore_pathname_and_keep_the_host_and_limit()
    {
        var q = Plan().Pages;
        Assert.Contains("MAX(e.host) AS host", q.Sql);
        Assert.Contains("LIMIT 50", q.Sql);
        Assert.DoesNotContain("e.pathname = ", q.Sql);
        Assert.Contains("e.pathname IS NOT NULL", q.Sql);
    }

    [Fact]
    public void Pages_only_runs_when_pathname_is_missing()
    {
        var plan = Plan(pathname: null);
        Assert.Null(plan.Points);
        Assert.Null(plan.Elements);
        Assert.Contains("LIMIT 50", plan.Pages.Sql);
    }

    [Fact]
    public void Meta_row_carries_max_y_and_total_clicks()
    {
        var q = Plan().Points!;
        Assert.Contains("UNION ALL", q.Sql);
        Assert.Contains("max_y", q.Sql);
        Assert.Contains("total_clicks", q.Sql);
    }

    [Fact]
    public void Filters_are_added_as_parameters()
    {
        var q = Plan(filters: [EventFilter("$el_tag", "button")]).Points!;
        Assert.Contains("get_json_string(e.properties", q.Sql);
        Assert.Contains(q.Parameters, p => Equals(p.Value, "button"));
        Assert.DoesNotContain("'button'", q.Sql);
    }
}
