using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Flags;

public static class FlagErrors
{
    public static ApiError TooManyFlags(object? maxFlagsPerProject) =>
        new("flag.too_many_flags", $"A project can have at most {maxFlagsPerProject} flags");

    public static readonly ApiError KeyCannotChangedCreateNewFlag = new("flag.key_cannot_changed_create_new_flag", "key cannot be changed; create a new flag instead");

    public static ApiError UnknownCohorts(object? value) =>
        new("flag.unknown_cohorts", $"Unknown cohort in this project: {value}");

    public static ApiError NameCharacters(object? maxNameLength) =>
        new("flag.name_characters", $"name can be at most {maxNameLength} characters");

    public static ApiError DescriptionCharacters(object? maxDescriptionLength) =>
        new("flag.description_characters", $"description can be at most {maxDescriptionLength} characters");

    public static readonly ApiError FlagNotFound = new("flag.not_found", "Flag not found");

    public static ApiError KeyTaken(object? key) =>
        new("flag.key_taken", $"A flag with the key '{key}' already exists in this project");

    public static ApiError VariantsLockedWhileExperimentRunningStop(object? key, object? experiment) =>
        new("flag.variants_locked_while_experiment_running_stop", $"The variants of '{key}' are locked while the experiment '{experiment}' is running; stop the experiment to change them");

    public static ApiError DeleteBlockedByExperiments(IReadOnlyCollection<string> names) =>
        new("flag.delete_blocked_by_experiments", $"The flag is used by {Plural("the experiment", names)} {Quoted(names)}; delete them first");

    static string Plural(string noun, IReadOnlyCollection<string> names) => names.Count > 1 ? noun + "s" : noun;

    static string Quoted(IEnumerable<string> names) => string.Join(", ", names.Select(n => $"'{n}'"));
}
