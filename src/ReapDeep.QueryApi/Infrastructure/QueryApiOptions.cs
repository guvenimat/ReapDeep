using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.QueryApi.Infrastructure;

public sealed class QueryApiOptions
{
    public const string Section = "QueryApi";

    public string CorsOrigins { get; set; } = "";
    public bool AllowExplain { get; set; }
    [Range(0, 86_400)] public int ResultCacheSeconds { get; set; }
    [Range(1, 1_000_000)] public int RequestsPerMinutePerPrincipal { get; set; }
    [Range(1, 1_000_000)] public int RequestsPerMinutePerProject { get; set; }
    [Range(1, 3600)] public int StarRocksCommandTimeoutSeconds { get; set; }

    public string[] Origins => SettingsRegistration.List(CorsOrigins);
    public TimeSpan ResultCacheTtl => TimeSpan.FromSeconds(ResultCacheSeconds);
}

[OptionsValidator]
public sealed partial class QueryApiOptionsValidator : IValidateOptions<QueryApiOptions>;
