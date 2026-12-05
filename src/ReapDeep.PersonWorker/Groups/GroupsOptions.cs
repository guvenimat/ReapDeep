using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.PersonWorker.Groups;

public sealed class GroupsOptions
{
    public const string Section = "Groups";

    [Range(1, 50)] public int MaxTypes { get; set; }
    [Range(1, 3600)] public int SyncSeconds { get; set; }
    [Range(1, 10_000)] public int SyncBatchSize { get; set; }
    [Range(1, 3600)] public int DeletionPollSeconds { get; set; }
    [Range(1, 10_000)] public int DeletionBatchSize { get; set; }
}

[OptionsValidator]
public sealed partial class GroupsOptionsValidator : IValidateOptions<GroupsOptions>;
