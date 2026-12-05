namespace ReapDeep.Analytics.Sql;

public static class GroupSql
{
    public static SqlQuery Upsert(long projectId, string groupType, string groupKey, string propertiesJson, DateTime updatedAt)
    {
        var b = new SqlBuilder(projectId, updatedAt, updatedAt);
        return b.Build($"""
            INSERT INTO analytics.groups (project_id, group_type, group_key, properties, updated_at)
            VALUES ({b.P(projectId)}, {b.P(groupType)}, {b.P(groupKey)}, {b.P(propertiesJson)}, {b.P(updatedAt)})
            """);
    }

    public static SqlQuery Delete(long projectId, string groupType, string? groupKey)
    {
        var b = new SqlBuilder(projectId, DateTime.UtcNow, DateTime.UtcNow);
        var filter = groupKey is null ? "" : $" AND group_key = {b.P(groupKey)}";
        return b.Build($"DELETE FROM analytics.groups WHERE project_id = {b.P(projectId)} AND group_type = {b.P(groupType)}{filter}");
    }
}
