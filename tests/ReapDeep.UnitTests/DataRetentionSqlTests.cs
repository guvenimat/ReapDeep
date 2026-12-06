using ReapDeep.Analytics.Sql;

namespace ReapDeep.UnitTests;

public class DataRetentionSqlTests
{
    [Fact]
    public void Events_before_the_floor_are_deleted_with_parameters()
    {
        var floor = new DateTime(2026, 11, 6, 0, 0, 0, DateTimeKind.Utc);
        var q = DataRetentionSql.DeleteEventsBefore(7, floor);

        Assert.Matches(@"^DELETE FROM analytics\.events WHERE project_id = @p\d+ AND timestamp < @p\d+$", q.Sql);
        Assert.Contains(q.Parameters, p => p.Value is long v && v == 7);
        Assert.Contains(q.Parameters, p => p.Value is DateTime d && d == floor);
    }

    [Fact]
    public void Cohort_history_before_the_floor_is_deleted_with_parameters()
    {
        var floor = new DateTime(2026, 11, 6, 0, 0, 0, DateTimeKind.Utc);
        var q = DataRetentionSql.DeleteCohortHistoryBefore(9, floor);

        Assert.Matches(@"^DELETE FROM analytics\.cohort_members_history WHERE project_id = @p\d+ AND snapshot_day < @p\d+$", q.Sql);
        Assert.Contains(q.Parameters, p => p.Value is long v && v == 9);
        Assert.Contains(q.Parameters, p => p.Value is DateTime d && d == floor);
    }
}
