namespace ReapDeep.Analytics.Sql;

public static class ExportSql
{
    public static SqlQuery EventsForDay(SqlBuilder b, DateTime afterTimestamp, string afterEventId, int limit)
    {
        var person = b.Person();
        var ts = b.P(afterTimestamp);
        var id = b.P(afterEventId);
        b.Where($"(e.timestamp > {ts} OR (e.timestamp = {ts} AND e.event_id > {id}))");
        return b.Build(b.Select(
            $"e.event, e.event_id, e.timestamp, e.distinct_id, {person} AS person, " +
            "e.session_id, e.ip, e.lib, e.lib_version, e.item_id, CAST(e.properties AS VARCHAR) AS properties",
            orderBy: "e.timestamp ASC, e.event_id ASC",
            limit: limit));
    }
}
