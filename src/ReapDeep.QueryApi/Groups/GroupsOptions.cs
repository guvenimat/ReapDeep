using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.QueryApi.Groups;

public sealed class GroupsOptions
{
    public const string Section = "Groups";

    [Range(1, 50)] public int MaxTypes { get; set; }
}

[OptionsValidator]
public sealed partial class GroupsOptionsValidator : IValidateOptions<GroupsOptions>;
