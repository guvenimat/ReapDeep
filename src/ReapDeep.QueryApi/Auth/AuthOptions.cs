using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.QueryApi.Auth;

public sealed class AuthOptions
{
    public const string Section = "Auth";

    [Required] public string PublicUrl { get; set; } = "";
    public string? BootstrapEmail { get; set; }
    public string? BootstrapPassword { get; set; }
    public bool SecureCookie { get; set; }
    [Range(1, 365)] public int SessionDays { get; set; }
    [Range(1, 3600)] public int SessionCacheSeconds { get; set; }
    [Range(1, 3600)] public int ApiKeyCacheSeconds { get; set; }
    [Range(1, 3600)] public int UnknownApiKeyCacheSeconds { get; set; }
    [Range(1, 10_000)] public int LoginAttemptsPerMinute { get; set; }

    public string PublicBaseUrl => PublicUrl.TrimEnd('/');
    public TimeSpan SessionLifetime => TimeSpan.FromDays(SessionDays);
    public TimeSpan SessionCacheTtl => TimeSpan.FromSeconds(SessionCacheSeconds);
    public TimeSpan ApiKeyCacheTtl => TimeSpan.FromSeconds(ApiKeyCacheSeconds);
    public TimeSpan UnknownApiKeyCacheTtl => TimeSpan.FromSeconds(UnknownApiKeyCacheSeconds);
}

[OptionsValidator]
public sealed partial class AuthOptionsValidator : IValidateOptions<AuthOptions>;
