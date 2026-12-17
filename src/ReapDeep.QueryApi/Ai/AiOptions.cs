using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace ReapDeep.QueryApi.Ai;

public static class AiKinds
{
    public const string OpenAi = "openai";
    public const string Anthropic = "anthropic";
    public const string Ollama = "ollama";
    public const string Fake = "fake";

    public static readonly string[] All = [OpenAi, Anthropic, Ollama, Fake];
}

public sealed class AiOptions
{
    public const string Section = "Ai";

    public string DefaultProvider { get; set; } = "";
    public Dictionary<string, AiProviderOptions> Providers { get; set; } = [];

    [Range(1, 1_000_000)] public int DailyCallsPerProject { get; set; }
    [Range(0, 8760)] public int CacheHours { get; set; }
    [Range(1, 600)] public int TimeoutSeconds { get; set; }
    [Range(1, 3600)] public int DigestPollSeconds { get; set; }

    public TimeSpan CacheTtl => TimeSpan.FromHours(CacheHours);
    public TimeSpan Timeout => TimeSpan.FromSeconds(TimeoutSeconds);
    public TimeSpan DigestPollInterval => TimeSpan.FromSeconds(DigestPollSeconds);
}

public sealed class AiProviderOptions
{
    public string Kind { get; set; } = "";
    public bool Enabled { get; set; }
    public string Label { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";
    public string? ApiKey { get; set; }
    public string? Effort { get; set; }
    public int MaxOutputTokens { get; set; }
    public decimal InputPricePerMillion { get; set; }
    public decimal CachedInputPricePerMillion { get; set; }
    public decimal OutputPricePerMillion { get; set; }

    public string NormalizedKind => Kind.Trim().ToLowerInvariant();
    public bool IsAvailable => Enabled && (NormalizedKind is AiKinds.Fake or AiKinds.Ollama || !string.IsNullOrWhiteSpace(ApiKey));
    public string Endpoint => BaseUrl.TrimEnd('/');
    public string? ReasoningEffort => string.IsNullOrWhiteSpace(Effort) ? null : Effort.Trim().ToLowerInvariant();
    public string ModelLabel => NormalizedKind == AiKinds.Fake ? "fake model (tests)" : Model;
}

[OptionsValidator]
public sealed partial class AiOptionsValidator : IValidateOptions<AiOptions>;

public sealed partial class AiProvidersValidator : IValidateOptions<AiOptions>
{
    [GeneratedRegex(@"^[a-z0-9_-]{1,40}$")]
    private static partial Regex ProfileNamePattern();

    public ValidateOptionsResult Validate(string? name, AiOptions options)
    {
        var failures = new List<string>();
        options.Providers ??= [];
        if (string.IsNullOrWhiteSpace(options.DefaultProvider) || !options.Providers.ContainsKey(options.DefaultProvider))
            failures.Add($"Ai:DefaultProvider must be one of the configured providers ({string.Join(", ", options.Providers.Keys)})");
        foreach (var (profile, provider) in options.Providers)
        {
            if (!ProfileNamePattern().IsMatch(profile))
                failures.Add($"Ai:Providers:{profile} name must match ^[a-z0-9_-]{{1,40}}$");
            var kind = provider.NormalizedKind;
            if (!AiKinds.All.Contains(kind, StringComparer.Ordinal))
                failures.Add($"Ai:Providers:{profile}:Kind must be one of {string.Join(", ", AiKinds.All)}");
            if (kind != AiKinds.Fake && (string.IsNullOrWhiteSpace(provider.BaseUrl) || string.IsNullOrWhiteSpace(provider.Model)))
                failures.Add($"Ai:Providers:{profile}:BaseUrl and Model are required");
            if (provider.MaxOutputTokens is < 1 or > 1_000_000)
                failures.Add($"Ai:Providers:{profile}:MaxOutputTokens must be between 1 and 1000000");
            if (provider.InputPricePerMillion < 0 || provider.CachedInputPricePerMillion < 0 || provider.OutputPricePerMillion < 0)
                failures.Add($"Ai:Providers:{profile}:prices must be zero or greater");
        }
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

public sealed class PlatformOptions
{
    public const string Section = "Platform";

    public string AdminEmails { get; set; } = "";
    public string ViewerEmails { get; set; } = "";
}
