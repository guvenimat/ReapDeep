using System.Text.RegularExpressions;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Sql;

namespace ReapDeep.UnitTests;

public class ReplaySqlTests
{
    static readonly DateTime From = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    static readonly DateTime To = new(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);

    static SqlQuery Query() => ReplaySql.Events(new SqlBuilder(42, From, To), "session-1", 1000);

    [Fact]
    public void Events_keep_the_tenant_and_time_filters_as_parameters()
    {
        var q = Query();
        Assert.Contains("e.project_id = @p0 AND e.timestamp >= @p1 AND e.timestamp < @p2", q.Sql);
        Assert.Equal(42L, q.Parameters[0].Value);
        Assert.Equal(From, q.Parameters[1].Value);
        Assert.Equal(To, q.Parameters[2].Value);
    }

    [Fact]
    public void Events_filter_by_the_session_id_parameter()
    {
        var q = Query();
        var session = Assert.Single(q.Parameters, p => Equals(p.Value, "session-1"));
        Assert.Contains($"e.session_id = {session.Name}", q.Sql);
    }

    [Fact]
    public void Events_use_the_left_join_person_expression()
    {
        var q = Query();
        Assert.Contains("COALESCE(pdi.person_id, e.distinct_id) AS person", q.Sql);
        Assert.Contains("LEFT JOIN analytics.person_distinct_ids pdi", q.Sql);
        Assert.DoesNotContain("INNER JOIN", q.Sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Events_order_ascending_and_limit()
    {
        var q = Query();
        Assert.Contains("ORDER BY e.timestamp ASC LIMIT 1000", q.Sql);
        Assert.DoesNotContain("'session-1'", q.Sql);
    }
}
