using System.Text.Json;
using ReapDeep.Destinations;

namespace ReapDeep.PersonWorker.Destinations;

public static class DestinationExportPlanner
{
    public static DateOnly StartDay(DateTime createdAt, int backfillDays) =>
        DateOnly.FromDateTime(createdAt).AddDays(-Math.Clamp(backfillDays, 0, 30));

    public static bool IsAutomaticDayDue(DateOnly day, DateTime now, int graceMinutes) =>
        now >= day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddMinutes(graceMinutes);

    public static IReadOnlyList<DateOnly> DueDays(DestinationRepository.DestinationRecord destination, DateTime now, DestinationsOptions options)
    {
        var config = JsonDocument.Parse(destination.ConfigJson).RootElement;
        var start = StartDay(destination.CreatedAt, DestinationConfigParser.ParseBackfillDays(config));
        var yesterday = DateOnly.FromDateTime(now).AddDays(-1);
        var days = new List<DateOnly>();
        for (var day = start; day <= yesterday; day = day.AddDays(1))
            if (IsAutomaticDayDue(day, now, options.ExportGraceMinutes)) days.Add(day);
        return days;
    }

    public static DateTime? NextAttempt(int attempts, DateTime now, DestinationsOptions options)
    {
        if (attempts >= options.ExportMaxAttempts) return null;
        var minutes = Math.Min(60, Math.Pow(2, Math.Max(1, attempts)) * 5);
        return now.AddMinutes(minutes);
    }

    public static bool PersonsSyncDue(DateTime? syncedAt, DateTime now, int hours) =>
        syncedAt is null || syncedAt < now.AddHours(-hours);
}
