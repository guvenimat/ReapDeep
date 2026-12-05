using ReapDeep.Analytics.Sql;

namespace ReapDeep.UnitTests;

public class ReplayDeletionSqlTests
{
    [Fact]
    public void Person_deletion_marks_replay_sessions_by_distinct_ids()
    {
        Assert.Contains("UPDATE replay_sessions", ReplayDeletionSql.MarkSessionsByDistinctIds);
        Assert.Contains("project_id = @ProjectId", ReplayDeletionSql.MarkSessionsByDistinctIds);
        Assert.Contains("distinct_id = ANY(@DistinctIds)", ReplayDeletionSql.MarkSessionsByDistinctIds);
        Assert.Contains("deleted_at IS NULL", ReplayDeletionSql.MarkSessionsByDistinctIds);
    }
}
