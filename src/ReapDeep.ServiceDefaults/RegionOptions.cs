using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using ReapDeep.Analytics;

namespace ReapDeep.ServiceDefaults;

public sealed class RegionOptions
{
    public const string Section = "Region";

    [Required] public string Current { get; set; } = "";
    [Required] public Dictionary<string, RegionHost> Hosts { get; set; } = [];

    public RegionHost? Host(string region) => Hosts.GetValueOrDefault(region);
}

public sealed class RegionHost
{
    [Required, Url] public string IngestUrl { get; set; } = "";
    [Required, Url] public string DashboardUrl { get; set; } = "";
    [Required, Url] public string RecommenderUrl { get; set; } = "";
}

[OptionsValidator]
public sealed partial class RegionOptionsValidator : IValidateOptions<RegionOptions>;

public sealed class RegionOptionsCoverageValidator : IValidateOptions<RegionOptions>
{
    public ValidateOptionsResult Validate(string? name, RegionOptions options)
    {
        var failures = new List<string>();
        if (options.Current is null || !DataRegions.All.Contains(options.Current, StringComparer.Ordinal))
            failures.Add($"Region:Current must be one of {string.Join(", ", DataRegions.All)}");
        foreach (var region in DataRegions.All)
        {
            if (options.Hosts?.GetValueOrDefault(region) is not { } host)
            {
                failures.Add($"Region:Hosts must have an entry for {region}");
                continue;
            }
            Url(failures, region, nameof(host.IngestUrl), host.IngestUrl);
            Url(failures, region, nameof(host.DashboardUrl), host.DashboardUrl);
            Url(failures, region, nameof(host.RecommenderUrl), host.RecommenderUrl);
        }
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    static void Url(List<string> failures, string region, string field, string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            failures.Add($"Region:Hosts:{region}:{field} must be an absolute http(s) URL");
    }
}
