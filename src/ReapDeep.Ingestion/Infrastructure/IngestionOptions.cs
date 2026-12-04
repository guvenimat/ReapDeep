using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.Ingestion.Infrastructure;

public sealed class IngestionOptions
{
    public const string Section = "Ingestion";

    [Range(1, 86_400)] public int DedupSeconds { get; set; }
    [Range(0, 10_000_000)] public int EventsPerSecondPerProject { get; set; }
    [Range(1, 3600)] public int ProjectRefreshSeconds { get; set; }
    [Range(1, 600)] public int RetrySeconds { get; set; }
    [Range(1, 3600)] public int DefinitionFlushSeconds { get; set; }
    [Range(1, 1_000_000)] public int DefinitionMaxBatch { get; set; }
    [Range(1, 3650)] public int IdempotencyDays { get; set; }
    [Range(10, 86_400)] public int IdempotencyPendingSeconds { get; set; }
    [Range(60, 86_400)] public int IdempotencyCleanupSeconds { get; set; }

    public TimeSpan DedupWindow => TimeSpan.FromSeconds(DedupSeconds);
    public TimeSpan ProjectRefreshInterval => TimeSpan.FromSeconds(ProjectRefreshSeconds);
    public TimeSpan RetryInterval => TimeSpan.FromSeconds(RetrySeconds);
    public TimeSpan DefinitionFlushInterval => TimeSpan.FromSeconds(DefinitionFlushSeconds);
    public TimeSpan IdempotencyRetention => TimeSpan.FromDays(IdempotencyDays);
    public TimeSpan IdempotencyPendingTimeout => TimeSpan.FromSeconds(IdempotencyPendingSeconds);
    public TimeSpan IdempotencyCleanupInterval => TimeSpan.FromSeconds(IdempotencyCleanupSeconds);
}

[OptionsValidator]
public sealed partial class IngestionOptionsValidator : IValidateOptions<IngestionOptions>;
