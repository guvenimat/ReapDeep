using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.PersonWorker.Cohorts;

public sealed class CohortOptions
{
    public const string Section = "Cohorts";

    [Range(1, 3600)] public int PollSeconds { get; set; }
    [Range(1, 31_536_000)] public int MaxRefreshSeconds { get; set; }
    [Range(0, 86_400)] public int VersionGraceSeconds { get; set; }
    [Range(1, 64)] public int Concurrency { get; set; }
    [Range(0, 3650)] public int HistoryRetentionDays { get; set; }
    [Range(1, 3600)] public int FlagSyncSeconds { get; set; }
    [Range(1, 100_000)] public int FlagSyncInsertBatch { get; set; }
    [Range(1, 100_000)] public int StaticChunkSize { get; set; }

    public TimeSpan PollInterval => TimeSpan.FromSeconds(PollSeconds);
    public TimeSpan MaxRefreshInterval => TimeSpan.FromSeconds(MaxRefreshSeconds);
    public TimeSpan VersionGrace => TimeSpan.FromSeconds(VersionGraceSeconds);
    public TimeSpan FlagSyncInterval => TimeSpan.FromSeconds(FlagSyncSeconds);
}

[OptionsValidator]
public sealed partial class CohortOptionsValidator : IValidateOptions<CohortOptions>;
