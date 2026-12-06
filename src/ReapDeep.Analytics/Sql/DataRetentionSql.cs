using System.Globalization;

namespace ReapDeep.Analytics.Sql;

public static class DataRetentionSql
{
    public static SqlQuery DeleteEventsBefore(long projectId, DateTime floorUtc)
    {
        var b = new SqlBuilder(projectId, floorUtc, floorUtc);
        return b.Build($"DELETE FROM analytics.events WHERE project_id = {b.P(projectId)} AND timestamp < {b.P(Text(floorUtc, "yyyy-MM-dd HH:mm:ss"))}");
    }

    public static SqlQuery DeleteCohortHistoryBefore(long projectId, DateTime floorDay)
    {
        var b = new SqlBuilder(projectId, floorDay, floorDay);
        return b.Build($"DELETE FROM analytics.cohort_members_history WHERE project_id = {b.P(projectId)} AND snapshot_day < {b.P(Text(floorDay, "yyyy-MM-dd"))}");
    }

    static string Text(DateTime value, string format) => value.ToString(format, CultureInfo.InvariantCulture);
}
