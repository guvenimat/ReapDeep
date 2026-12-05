using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.Ingestion.Definitions;

public sealed class GroupsOptions
{
    public const string Section = "Groups";

    [Range(1, 50)] public int MaxTypes { get; set; }
    [Range(1, 10_000)] public int MaxGroupsPerFlush { get; set; }
}

[OptionsValidator]
public sealed partial class GroupsOptionsValidator : IValidateOptions<GroupsOptions>;
