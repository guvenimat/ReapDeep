using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.QueryApi.Scim;

public sealed class ScimOptions
{
    public const string Section = "Scim";

    [Range(1, 100_000)] public int RequestsPerMinute { get; set; }
    [Range(1, 100_000)] public int UnauthenticatedRequestsPerMinute { get; set; }
    [Range(1, 100)] public int MaxTokensPerOrganization { get; set; }
    [Range(1, 1000)] public int MaxPageSize { get; set; }
    [Range(1, 3600)] public int LastUsedUpdateSeconds { get; set; }
    [Range(1, 3600)] public int TokenCacheSeconds { get; set; }
}

[OptionsValidator]
public sealed partial class ScimOptionsValidator : IValidateOptions<ScimOptions>;
