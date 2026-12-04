using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.QueryApi.Ai;

public sealed class AiOptions
{
    public const string Section = "Ai";
    public const string Fake = "fake";
    public const string OpenAiCompatible = "openai";

    public string? Provider { get; set; }
    [Required] public string BaseUrl { get; set; } = "";
    [Required] public string Model { get; set; } = "";
    public string? ApiKey { get; set; }
    public string? Effort { get; set; }
    [Range(1, 1_000_000)] public int DailyCallsPerProject { get; set; }
    [Range(0, 8760)] public int CacheHours { get; set; }
    [Range(1, 1_000_000)] public int MaxOutputTokens { get; set; }
    [Range(1, 600)] public int TimeoutSeconds { get; set; }
    [Range(1, 3600)] public int DigestPollSeconds { get; set; }

    public string Kind => (string.IsNullOrWhiteSpace(Provider) ? string.IsNullOrWhiteSpace(ApiKey) ? "" : OpenAiCompatible : Provider).Trim().ToLowerInvariant();
    public bool Configured => Kind == Fake || !string.IsNullOrWhiteSpace(ApiKey);
    public string Label => Kind == Fake ? "fake model (tests)" : Model;
    public string Endpoint => BaseUrl.TrimEnd('/');
    public string? ReasoningEffort => string.IsNullOrWhiteSpace(Effort) ? null : Effort.Trim().ToLowerInvariant();
    public TimeSpan CacheTtl => TimeSpan.FromHours(CacheHours);
    public TimeSpan Timeout => TimeSpan.FromSeconds(TimeoutSeconds);
    public TimeSpan DigestPollInterval => TimeSpan.FromSeconds(DigestPollSeconds);
}

[OptionsValidator]
public sealed partial class AiOptionsValidator : IValidateOptions<AiOptions>;

public sealed class PlatformOptions
{
    public const string Section = "Platform";

    public string AdminEmails { get; set; } = "";
    public string ViewerEmails { get; set; } = "";
}
