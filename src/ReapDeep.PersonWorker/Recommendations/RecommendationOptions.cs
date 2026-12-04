using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.PersonWorker.Recommendations;

public sealed class RecommendationOptions
{
    public const string Section = "Recommendations";

    [Range(1, 3600)] public int PollSeconds { get; set; }
    [Range(1, 31_536_000)] public int RefreshSeconds { get; set; }
    [Range(1, 100_000)] public int HistoryBatchSize { get; set; }

    public TimeSpan PollInterval => TimeSpan.FromSeconds(PollSeconds);
    public TimeSpan RefreshInterval => TimeSpan.FromSeconds(RefreshSeconds);
}

[OptionsValidator]
public sealed partial class RecommendationOptionsValidator : IValidateOptions<RecommendationOptions>;
