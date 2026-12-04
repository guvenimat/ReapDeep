using ReapDeep.Ingestion.Infrastructure;

namespace ReapDeep.Ingestion.Definitions;

public sealed class DefinitionWriter(DefinitionTracker tracker, DefinitionRepository definitions, IngestionOptions options, ILogger<DefinitionWriter> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(options.DefinitionFlushInterval, ct);
            }
            catch (OperationCanceledException)
            {
            }
            await FlushAsync();
        }
    }

    async Task FlushAsync()
    {
        var batch = tracker.Drain(options.DefinitionMaxBatch);
        if (batch.Count == 0) return;
        try
        {
            await definitions.WriteAsync(batch);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Failed to write {Count} event/property definitions; they are retried when seen again", batch.Count);
            tracker.Forget(batch.Select(d => d.Key));
        }
    }
}
