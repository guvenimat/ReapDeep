using ReapDeep.Destinations;
using ReapDeep.PersonWorker.Destinations;

namespace ReapDeep.UnitTests;

public class DestinationSupervisorPlanTests
{
    static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    static DestinationRepository.DestinationRecord Destination(long id, string type = DestinationTypes.Webhook, string status = DestinationStatuses.Active,
        DateTime? updated = null) =>
        new(id, 1, $"d{id}", type, status, "{}", null, null, null, null, null, null, null, Now, updated ?? Now);

    [Fact]
    public void Starts_active_streaming_destinations()
    {
        var plan = DestinationReconcilePlan.Build([Destination(1), Destination(2)], [], 20);
        Assert.Equal([1L, 2L], plan.Start);
        Assert.Empty(plan.Stop);
    }

    [Fact]
    public void Stops_paused_and_failing_destinations()
    {
        var running = new[] { new RunnerState(1, Now), new RunnerState(2, Now) };
        var plan = DestinationReconcilePlan.Build([Destination(1, status: DestinationStatuses.Paused), Destination(2, status: DestinationStatuses.Failing)],
            running, 20);
        Assert.Equal([1L, 2L], plan.Stop);
        Assert.Empty(plan.Start);
    }

    [Fact]
    public void Restarts_on_updated_at_change()
    {
        var destination = Destination(1, updated: Now.AddMinutes(1));
        var plan = DestinationReconcilePlan.Build([destination], [new RunnerState(1, Now)], 20);
        Assert.Equal([1L], plan.Restart);
        Assert.Equal([1L], plan.Start);
    }

    [Fact]
    public void Stops_missing_destinations()
    {
        var plan = DestinationReconcilePlan.Build([], [new RunnerState(1, Now)], 20);
        Assert.Equal([1L], plan.Stop);
    }

    [Fact]
    public void Marks_destinations_over_the_cap_failing()
    {
        var plan = DestinationReconcilePlan.Build([Destination(1), Destination(2), Destination(3)], [], 2);
        Assert.Equal([1L, 2L], plan.Start);
        Assert.Equal([3L], plan.MarkFailing.Select(d => d.Id));
    }

    [Fact]
    public void S3_destinations_never_start_a_streaming_runner()
    {
        var plan = DestinationReconcilePlan.Build([Destination(1, type: DestinationTypes.S3)], [], 20);
        Assert.Empty(plan.Start);
    }

    [Fact]
    public void Worker_writes_do_not_restart_the_runner()
    {
        var record = new DestinationRepository.DestinationRecord(1, 1, "d1", DestinationTypes.Webhook, DestinationStatuses.Active, "{}", null, null,
            Now, "temporary", null, null, null, Now, Now);
        var plan = DestinationReconcilePlan.Build([record], [new RunnerState(1, Now)], 20);
        Assert.Empty(plan.Restart);
        Assert.Empty(plan.Start);
    }
}
