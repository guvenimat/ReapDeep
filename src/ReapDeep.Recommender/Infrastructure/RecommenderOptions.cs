using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.Recommender.Infrastructure;

public sealed class RecommenderOptions
{
    public const string Section = "Recommender";

    [Range(1, 3600)] public int RefreshSeconds { get; set; }
    [Range(1, 3600)] public int FlagRefreshSeconds { get; set; }
    [Range(1, 3600)] public int ProjectRefreshSeconds { get; set; }
    [Range(1, 600)] public int RetrySeconds { get; set; }
    [Range(0, 10_000_000)] public int RequestsPerMinutePerIp { get; set; }
    public string RateLimitExemptNetworks { get; set; } = "";

    public TimeSpan RefreshInterval => TimeSpan.FromSeconds(RefreshSeconds);
    public TimeSpan FlagRefreshInterval => TimeSpan.FromSeconds(FlagRefreshSeconds);
    public TimeSpan ProjectRefreshInterval => TimeSpan.FromSeconds(ProjectRefreshSeconds);
    public TimeSpan RetryInterval => TimeSpan.FromSeconds(RetrySeconds);
    public string[] ExemptNetworks => SettingsRegistration.List(RateLimitExemptNetworks);
}

[OptionsValidator]
public sealed partial class RecommenderOptionsValidator : IValidateOptions<RecommenderOptions>;
