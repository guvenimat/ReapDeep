using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.PersonWorker.Deletion;

public sealed class DeletionOptions
{
    public const string Section = "Deletion";

    [Range(1, 31_536_000)] public int IntervalSeconds { get; set; }
    [Range(0, 31_536_000)] public int MinAgeSeconds { get; set; }
    [Range(0, 31_536_000)] public int TombstoneSeconds { get; set; }
    [Range(1, 100_000)] public int BatchSize { get; set; }
    [Range(1, 100_000)] public int StarRocksChunkSize { get; set; }

    public TimeSpan Interval => TimeSpan.FromSeconds(IntervalSeconds);
    public TimeSpan MinAge => TimeSpan.FromSeconds(MinAgeSeconds);
    public TimeSpan TombstoneDelay => TimeSpan.FromSeconds(TombstoneSeconds);
}

[OptionsValidator]
public sealed partial class DeletionOptionsValidator : IValidateOptions<DeletionOptions>;

public sealed class ProjectDeletionOptions
{
    public const string Section = "ProjectDeletion";

    [Range(1, 3600)] public int PollSeconds { get; set; }
    [Range(0, 31_536_000)] public int DelaySeconds { get; set; }

    public TimeSpan PollInterval => TimeSpan.FromSeconds(PollSeconds);
}

[OptionsValidator]
public sealed partial class ProjectDeletionOptionsValidator : IValidateOptions<ProjectDeletionOptions>;
