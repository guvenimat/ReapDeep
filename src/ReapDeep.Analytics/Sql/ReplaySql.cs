namespace ReapDeep.Analytics.Sql;

public static class ReplaySql
{
    public static SqlQuery Events(SqlBuilder b, string sessionId, int limit)
    {
        b.Where($"e.session_id = {b.P(sessionId)}");
        return b.Build(b.Select(
            $"e.event_id, e.event, e.timestamp, e.distinct_id, {b.Person()} AS person, CAST(e.properties AS VARCHAR), " +
            string.Join(", ", ColumnMapper.EventColumnList.Select(c => $"CAST(e.{c} AS VARCHAR)")),
            orderBy: "e.timestamp ASC", limit: limit));
    }
}
