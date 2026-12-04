using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Actions;

public static class ActionErrors
{
    public static ApiError TooManyActions(object? maxActions) =>
        new("action.too_many_actions", $"A project can have at most {maxActions} actions");

    public static readonly ApiError DescriptionCharacters = new("action.description_characters", "description can be at most 500 characters");

    public static ApiError EventsMustContainEventNames(object? maxEvents) =>
        new("action.events_must_contain_event_names", $"events must contain 1-{maxEvents} event names");

    public static ApiError NameTaken(object? name) =>
        new("action.name_taken", $"An action named '{name}' already exists");

    public static readonly ApiError ActionNotFound = new("action.not_found", "Action not found");

    public static ApiError RenameBlockedByCohorts(IReadOnlyCollection<string> names) =>
        new("action.rename_blocked_by_cohorts", $"The action is used by {Plural("the cohort", names)} {Quoted(names)}; it cannot be renamed while a cohort uses it");

    public static ApiError DeleteBlockedByCohorts(IReadOnlyCollection<string> names) =>
        new("action.delete_blocked_by_cohorts", $"The action is used by {Plural("the cohort", names)} {Quoted(names)}; remove it from the cohort first");

    public static ApiError UnknownAction(object? name) =>
        new("action.unknown_action", $"Unknown action: '{name}'");

    static string Plural(string noun, IReadOnlyCollection<string> names) => names.Count > 1 ? noun + "s" : noun;

    static string Quoted(IEnumerable<string> names) => string.Join(", ", names.Select(n => $"'{n}'"));
}
