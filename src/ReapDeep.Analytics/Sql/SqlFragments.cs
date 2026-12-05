namespace ReapDeep.Analytics.Sql;

static class SqlFragments
{
    public const string NoValue = "$none";

    public static string EventIs(SqlBuilder b, string eventName, IReadOnlyList<string>? events) => events is { Count: > 0 }
        ? $"e.event IN ({string.Join(", ", events.Select(b.P))})"
        : $"e.event = {b.P(eventName)}";

    public static string LocalTime(SqlBuilder b, TimeRange range, string tz, string timestamp = "e.timestamp") => range.FixedOffsetSeconds is { } offset
        ? $"seconds_add({timestamp}, {offset})"
        : $"convert_tz({timestamp}, 'UTC', {b.P(tz)})";

    public static string Bucket(SqlBuilder b, string interval, TimeRange range, string tz, string timestamp = "e.timestamp") =>
        $"date_trunc('{interval}', {LocalTime(b, range, tz, timestamp)})";

    public static string BreakdownValue(SqlBuilder b, Breakdown bd)
    {
        if (bd.Scope == "group")
        {
            Groups.GroupRules.ValidateType(bd.GroupType);
            return $"COALESCE(CAST({b.GroupProperty(bd.GroupType!, bd.Property)} AS VARCHAR), {b.P(NoValue)})";
        }
        Ensure.That(bd.GroupType is null, Groups.GroupErrors.TypeOnlyForGroupScope);
        return $"COALESCE(CAST({ColumnMapper.Expression(b, bd.Scope, bd.Property)} AS VARCHAR), {b.P(NoValue)})";
    }

    public static int Limit(Breakdown bd) => bd.Limit is null ? 10 : Math.Clamp(bd.Limit.Value, 1, 100);
}
