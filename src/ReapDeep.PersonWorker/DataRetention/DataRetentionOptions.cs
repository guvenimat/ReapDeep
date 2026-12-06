using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.PersonWorker.DataRetention;

public sealed class DataRetentionOptions
{
    public const string Section = "DataRetention";

    [Range(10, 86_400)] public int IntervalSeconds { get; set; }
    [Range(1, 1000)] public int BatchSize { get; set; }
}

[OptionsValidator]
public sealed partial class DataRetentionOptionsValidator : IValidateOptions<DataRetentionOptions>;
