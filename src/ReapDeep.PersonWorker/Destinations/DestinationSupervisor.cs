using System.Collections.Concurrent;
using ReapDeep.Destinations;
using ReapDeep.Kafka;

namespace ReapDeep.PersonWorker.Destinations;

public sealed class DestinationSupervisor(
    DestinationRepository repository,
    DestinationSettingsReader reader,
    DestinationsOptions options,
    KafkaSettings kafka,
    ILogger<DestinationSupervisor> log) : BackgroundService
{
    sealed record RunnerHandle(StreamingDestinationRunner Runner, CancellationTokenSource Cancellation, Task Task, DateTime UpdatedAt);

    readonly ConcurrentDictionary<long, RunnerHandle> _runners = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            log.LogInformation("Destinations are disabled");
            return;
        }

        using var timer = new PeriodicTimer(options.ReconcileInterval);
        do
        {
            try
            {
                await ReconcileAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Destination supervisor reconcile failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));

        await StopAllAsync();
    }

    async Task ReconcileAsync(CancellationToken ct)
    {
        var all = await repository.ListForSupervisorAsync(ct);
        var byId = all.ToDictionary(d => d.Id);
        var states = _runners.Values.Select(r => new RunnerState(r.Runner.DestinationId, r.UpdatedAt)).ToList();
        var plan = DestinationReconcilePlan.Build(all, states, options.MaxStreamingDestinations);
        foreach (var id in plan.Stop.Concat(plan.Restart).Distinct())
            await StopAsync(id);

        foreach (var destination in plan.MarkFailing)
        {
            await repository.SetFailingAsync(destination.Id, "Too many active streaming destinations; resume after another destination is paused",
                DateTime.UtcNow, ct);
            log.LogWarning("Destination {Destination}: over the streaming cap", destination.Id);
        }

        foreach (var id in plan.Start.Distinct())
            if (byId.TryGetValue(id, out var destination) && !_runners.ContainsKey(id))
                Start(destination);

        foreach (var (id, handle) in _runners)
            if (handle.Task.IsCompleted)
            {
                _runners.TryRemove(id, out _);
                await handle.Runner.DisposeAsync();
                if (handle.Task.IsFaulted) log.LogError(handle.Task.Exception, "Destination {Destination}: runner stopped with an error", id);
            }

    }

    void Start(DestinationRepository.DestinationRecord destination)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
        var runner = new StreamingDestinationRunner(destination, repository, reader, options, kafka, log);
        var task = Task.Run(() => runner.RunAsync(cts.Token));
        _runners[destination.Id] = new RunnerHandle(runner, cts, task, destination.UpdatedAt);
        log.LogInformation("Destination {Destination}: streaming runner started", destination.Id);
    }

    async Task StopAsync(long id)
    {
        if (!_runners.TryRemove(id, out var handle)) return;
        handle.Cancellation.Cancel();
        try
        {
            await handle.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Destination {Destination}: runner stop failed", id);
        }
        await handle.Runner.DisposeAsync();
        handle.Cancellation.Dispose();
        log.LogInformation("Destination {Destination}: streaming runner stopped", id);
    }

    async Task StopAllAsync()
    {
        foreach (var id in _runners.Keys.ToArray()) await StopAsync(id);
    }
}
