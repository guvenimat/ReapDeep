using ReapDeep.Analytics.Sql;

namespace ReapDeep.UnitTests;

public class ExportSqlTests
{
    static SqlQuery Query() => ExportSql.EventsForDay(new SqlBuilder(7, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
        new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc)), DateTime.UnixEpoch, "", 50000);

    [Fact]
    public void Filters_project_and_utc_day()
    {
        var query = Query();
        Assert.Contains("e.project_id = @p0", query.Sql);
        Assert.Contains("e.timestamp >= @p1", query.Sql);
        Assert.Contains("e.timestamp < @p2", query.Sql);
        Assert.Equal(7L, query.Parameters[0].Value);
    }

    [Fact]
    public void Uses_left_join_for_person()
    {
        var query = Query();
        Assert.Contains("LEFT JOIN analytics.person_distinct_ids pdi", query.Sql);
        Assert.DoesNotContain("INNER JOIN", query.Sql);
        Assert.Contains("COALESCE(pdi.person_id, e.distinct_id) AS person", query.Sql);
    }

    [Fact]
    public void Selects_export_columns_and_properties_text()
    {
        var query = Query();
        Assert.Contains("e.event", query.Sql);
        Assert.Contains("e.event_id", query.Sql);
        Assert.Contains("e.timestamp", query.Sql);
        Assert.Contains("e.distinct_id", query.Sql);
        Assert.Contains("e.session_id", query.Sql);
        Assert.Contains("e.ip", query.Sql);
        Assert.Contains("e.lib", query.Sql);
        Assert.Contains("e.lib_version", query.Sql);
        Assert.Contains("e.item_id", query.Sql);
        Assert.Contains("CAST(e.properties AS VARCHAR) AS properties", query.Sql);
    }

    [Fact]
    public void Uses_keyset_order_and_limit()
    {
        var query = Query();
        Assert.Contains("e.timestamp > @p3", query.Sql);
        Assert.Contains("e.timestamp = @p3", query.Sql);
        Assert.Contains("e.event_id > @p4", query.Sql);
        Assert.Contains("ORDER BY e.timestamp ASC, e.event_id ASC", query.Sql);
        Assert.Contains("LIMIT 50000", query.Sql);
    }
}
