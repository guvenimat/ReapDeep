using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.QueryApi.Sso;

public sealed class BackchannelRewrite
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
}

public sealed class SsoOptions
{
    public const string Section = "Sso";

    public string? EncryptionKey { get; set; }
    [Range(30, 3600)] public int TransactionSeconds { get; set; }
    [Range(1, 720)] public int SessionHours { get; set; }
    [Range(1, 86_400)] public int JwksCacheSeconds { get; set; }
    [Range(0, 600)] public int ClockSkewSeconds { get; set; }
    [Range(1, 120)] public int HttpTimeoutSeconds { get; set; }
    public bool AllowHttpIssuers { get; set; }
    public bool AllowPrivateIdentityProviders { get; set; }
    public List<BackchannelRewrite> BackchannelRewrites { get; set; } = [];

    public TimeSpan TransactionLifetime => TimeSpan.FromSeconds(TransactionSeconds);
    public TimeSpan SessionLifetime => TimeSpan.FromHours(SessionHours);
    public TimeSpan JwksCacheTtl => TimeSpan.FromSeconds(JwksCacheSeconds);
    public TimeSpan ClockSkew => TimeSpan.FromSeconds(ClockSkewSeconds);
    public TimeSpan HttpTimeout => TimeSpan.FromSeconds(HttpTimeoutSeconds);
}

[OptionsValidator]
public sealed partial class SsoOptionsValidator : IValidateOptions<SsoOptions>;
