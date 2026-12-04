using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.PersonWorker.Outbox;

public sealed class OutboxOptions
{
    public const string Section = "Outbox";

    [Range(1, 100_000)] public int BatchSize { get; set; }
    [Range(1, 60_000)] public int IdleDelayMilliseconds { get; set; }
    [Range(1, 3600)] public int ErrorDelaySeconds { get; set; }
    [Range(1, 3600)] public int StatsSeconds { get; set; }

    public TimeSpan IdleDelay => TimeSpan.FromMilliseconds(IdleDelayMilliseconds);
    public TimeSpan ErrorDelay => TimeSpan.FromSeconds(ErrorDelaySeconds);
    public TimeSpan StatsInterval => TimeSpan.FromSeconds(StatsSeconds);
}

[OptionsValidator]
public sealed partial class OutboxOptionsValidator : IValidateOptions<OutboxOptions>;
