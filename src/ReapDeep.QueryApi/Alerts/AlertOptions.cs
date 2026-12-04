using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.QueryApi.Alerts;

public sealed class AlertOptions
{
    public const string Section = "Alerts";

    public bool RunJob { get; set; }
    [Range(1, 3600)] public int PollSeconds { get; set; }
    [Range(1, 1000)] public int BatchSize { get; set; }
    public string RetryDelaysSeconds { get; set; } = "";
    public bool AllowPrivateWebhooks { get; set; }
    [ValidateObjectMembers] public SmtpOptions Smtp { get; set; } = new();

    public TimeSpan PollInterval => TimeSpan.FromSeconds(PollSeconds);
}

public sealed class SmtpOptions
{
    public string? Host { get; set; }
    [Range(1, 65_535)] public int Port { get; set; }
    [Required] public string From { get; set; } = "";
    public string? Username { get; set; }
    public string? Password { get; set; }
    public bool EnableSsl { get; set; }
}

[OptionsValidator]
public sealed partial class AlertOptionsValidator : IValidateOptions<AlertOptions>;
