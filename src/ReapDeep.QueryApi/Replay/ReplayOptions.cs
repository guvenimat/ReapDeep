using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.QueryApi.Replay;

public sealed class ReplayOptions
{
    public const string Section = "Replay";

    [Range(1, 3650)] public int RetentionDays { get; set; }
    [Range(1, 8_000_000)] public int BatchMaxBytes { get; set; }
    [Range(1, 10_000)] public int BatchMaxChunks { get; set; }
}

[OptionsValidator]
public sealed partial class ReplayOptionsValidator : IValidateOptions<ReplayOptions>;
