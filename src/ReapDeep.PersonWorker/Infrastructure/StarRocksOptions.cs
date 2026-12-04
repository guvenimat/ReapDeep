using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.PersonWorker.Infrastructure;

public sealed class StarRocksOptions
{
    public const string Section = "StarRocks";

    [Range(1, 86_400)] public int CommandTimeoutSeconds { get; set; }
}

[OptionsValidator]
public sealed partial class StarRocksOptionsValidator : IValidateOptions<StarRocksOptions>;
