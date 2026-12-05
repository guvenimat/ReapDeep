using ReapDeep.Destinations;
using ReapDeep.PersonWorker.Destinations;

namespace ReapDeep.UnitTests;

public class DestinationExportPlannerTests
{
    static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    static DestinationRepository.DestinationRecord Destination(int backfill = 0, DateTime? created = null) =>
        new(1, 1, "s3", DestinationTypes.S3, DestinationStatuses.Active,
            $$"""{"endpoint":null,"region":"us-east-1","bucket":"b","prefix":"","force_path_style":false,"backfill_days":{{backfill}}}""",
            null, null, null, null, null, null, null, created ?? new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), Now);

    [Fact]
    public void Automatic_days_stop_at_yesterday()
    {
        var options = new DestinationsOptions { ExportGraceMinutes = 0 };
        var days = DestinationExportPlanner.DueDays(Destination(), Now, options);
        Assert.Equal(new DateOnly(2026, 12, 1), days[0]);
        Assert.Equal(new DateOnly(2026, 12, 4), days[^1]);
    }

    [Fact]
    public void Grace_period_delays_the_most_recent_day()
    {
        var options = new DestinationsOptions { ExportGraceMinutes = 24 * 60 };
        var days = DestinationExportPlanner.DueDays(Destination(), Now, options);
        Assert.Equal(new DateOnly(2026, 12, 3), days[^1]);
    }

    [Fact]
    public void Backfill_days_start_before_creation()
    {
        var options = new DestinationsOptions { ExportGraceMinutes = 0 };
        var days = DestinationExportPlanner.DueDays(Destination(3), Now, options);
        Assert.Equal(new DateOnly(2026, 11, 28), days[0]);
    }

    [Fact]
    public void Next_attempt_stops_after_the_maximum()
    {
        var options = new DestinationsOptions { ExportMaxAttempts = 3 };
        Assert.NotNull(DestinationExportPlanner.NextAttempt(1, Now, options));
        Assert.Null(DestinationExportPlanner.NextAttempt(3, Now, options));
    }


    [Fact]
    public void Persons_sync_is_due_after_the_configured_hours()
    {
        Assert.True(DestinationExportPlanner.PersonsSyncDue(null, Now, 24));
        Assert.False(DestinationExportPlanner.PersonsSyncDue(Now.AddHours(-23), Now, 24));
        Assert.True(DestinationExportPlanner.PersonsSyncDue(Now.AddHours(-25), Now, 24));
    }
    [Fact]
    public void Manual_today_is_not_planned_automatically()
    {
        var options = new DestinationsOptions { ExportGraceMinutes = 0 };
        var days = DestinationExportPlanner.DueDays(Destination(), Now, options);
        Assert.DoesNotContain(new DateOnly(2026, 12, 5), days);
    }
}
