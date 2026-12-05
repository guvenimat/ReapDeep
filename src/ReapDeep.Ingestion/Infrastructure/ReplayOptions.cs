using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.Ingestion.Infrastructure;

public sealed class ReplayOptions
{
    public const string Section = "Replay";

    [Range(0, 1_000_000)] public int ChunksPerMinute { get; set; }
    [Range(1, 1_900_000)] public int MaxDecodedBytes { get; set; }
}

[OptionsValidator]
public sealed partial class ReplayOptionsValidator : IValidateOptions<ReplayOptions>;
