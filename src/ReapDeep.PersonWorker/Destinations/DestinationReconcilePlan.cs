using ReapDeep.Destinations;

namespace ReapDeep.PersonWorker.Destinations;

public sealed record RunnerState(long Id, DateTime UpdatedAt);

public sealed record DestinationReconcilePlan(
    IReadOnlyList<long> Start,
    IReadOnlyList<long> Stop,
    IReadOnlyList<long> Restart,
    IReadOnlyList<DestinationRepository.DestinationRecord> MarkFailing)
{
    public static DestinationReconcilePlan Build(IReadOnlyList<DestinationRepository.DestinationRecord> all,
        IReadOnlyCollection<RunnerState> running, int maxStreaming)
    {
        var byId = all.ToDictionary(d => d.Id);
        var runningById = running.ToDictionary(r => r.Id);
        var active = all.Where(d => d.Type is DestinationTypes.Webhook or DestinationTypes.Kafka && d.Status == DestinationStatuses.Active)
            .OrderBy(d => d.CreatedAt).ThenBy(d => d.Id).ToList();
        var allowed = active.Take(maxStreaming).ToHashSet();
        var over = active.Skip(maxStreaming).ToList();
        var stop = new List<long>();
        var restart = new List<long>();
        var start = new List<long>();

        foreach (var state in running)
        {
            if (!byId.TryGetValue(state.Id, out var destination) || !allowed.Contains(destination))
            {
                stop.Add(state.Id);
                continue;
            }
            if (destination.UpdatedAt != state.UpdatedAt)
            {
                restart.Add(state.Id);
                continue;
            }
        }

        var restartSet = restart.ToHashSet();
        var stopSet = stop.ToHashSet();
        foreach (var destination in allowed)
            if (!runningById.ContainsKey(destination.Id) || restartSet.Contains(destination.Id))
                start.Add(destination.Id);

        foreach (var destination in over)
            if (runningById.ContainsKey(destination.Id) && !stopSet.Contains(destination.Id))
                stop.Add(destination.Id);

        return new DestinationReconcilePlan(start, stop, restart, over);
    }
}
