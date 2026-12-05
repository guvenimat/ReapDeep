using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.PersonWorker.Replay;

public sealed class ReplayOptions
{
    public const string Section = "Replay";

    [Range(1, 3650)] public int RetentionDays { get; set; }
    [Range(1, 3600)] public int SweepSeconds { get; set; }
    [Range(1, 10_000)] public int CleanupBatchSize { get; set; }
}

[OptionsValidator]
public sealed partial class ReplayOptionsValidator : IValidateOptions<ReplayOptions>;
