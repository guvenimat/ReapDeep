using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.PersonWorker.Identity;

public sealed class IdentityOptions
{
    public const string Section = "Identity";

    [Range(1, 3600)] public int MaxRetryDelaySeconds { get; set; }
    [Range(1, 3600)] public int LagSeconds { get; set; }
    [Range(1, 5000)] public int BatchMaxMessages { get; set; }
    [Range(0, 1000)] public int BatchMaxWaitMilliseconds { get; set; }

    public long LagIntervalMilliseconds => LagSeconds * 1000L;
}

[OptionsValidator]
public sealed partial class IdentityOptionsValidator : IValidateOptions<IdentityOptions>;
