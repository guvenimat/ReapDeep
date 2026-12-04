using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.PersonWorker.Operations;

public sealed class RoutineLoadOptions
{
    public const string Section = "RoutineLoad";

    [Range(5, 3600)] public int CheckSeconds { get; set; }

    public TimeSpan CheckInterval => TimeSpan.FromSeconds(CheckSeconds);
}

[OptionsValidator]
public sealed partial class RoutineLoadOptionsValidator : IValidateOptions<RoutineLoadOptions>;
