using ReapDeep.Ingestion.Infrastructure;
using ReapDeep.Ingestion.Privacy;

namespace ReapDeep.Ingestion.Definitions;

public sealed class DefinitionWriter(DefinitionTracker tracker, DefinitionRepository definitions, SensitiveDataTracker sensitiveTracker,
    SensitiveDataRepository sensitiveFindings, IngestionOptions options, GroupsOptions groupOptions, ILogger<DefinitionWriter> log) : BackgroundService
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
        var groups = tracker.DrainGroups(groupOptions.MaxGroupsPerFlush);
        var findings = sensitiveTracker.Drain(options.DefinitionMaxBatch);
        if (batch.Count == 0 && groups.Count == 0 && findings.Count == 0) return;
        try
        {
            await definitions.WriteAsync(batch, groups);
            await sensitiveFindings.WriteAsync(findings, CancellationToken.None);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Failed to write {Count} definitions, {Groups} groups and {Findings} sensitive data findings; they are retried when seen again",
                batch.Count, groups.Count, findings.Count);
            tracker.Forget(batch.Select(d => d.Key));
            sensitiveTracker.Forget(findings);
        }
    }
}
