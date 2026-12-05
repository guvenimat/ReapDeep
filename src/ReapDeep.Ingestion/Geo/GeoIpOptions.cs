using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.Ingestion.Geo;

public sealed class GeoIpOptions
{
    public const string Section = "GeoIp";

    public string DatabasePath { get; set; } = null!;
    [Range(10, 86_400)] public int ReloadSeconds { get; set; }
}

[OptionsValidator]
public sealed partial class GeoIpOptionsValidator : IValidateOptions<GeoIpOptions>;
