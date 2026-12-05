namespace ReapDeep.Analytics.Sql;

public static class ReplayDeletionSql
{
    public const string MarkSessionsByDistinctIds = """
        UPDATE replay_sessions SET deleted_at = now(), updated_at = now()
        WHERE project_id = @ProjectId AND distinct_id = ANY(@DistinctIds) AND deleted_at IS NULL
        """;
}
