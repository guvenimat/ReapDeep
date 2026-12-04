using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.Ingestion.Infrastructure;

public sealed class RedisOptions
{
    public const string Section = "Redis";

    [Range(100, 60_000)] public int ConnectTimeoutMilliseconds { get; set; }
    [Range(50, 60_000)] public int OperationTimeoutMilliseconds { get; set; }
    public string CaFile { get; set; } = "";
}

[OptionsValidator]
public sealed partial class RedisOptionsValidator : IValidateOptions<RedisOptions>;
