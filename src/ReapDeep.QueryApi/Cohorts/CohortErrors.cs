using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Cohorts;

public static class CohortErrors
{
    public static readonly ApiError DescriptionCharacters = new("cohort.description_characters", "description can be at most 1000 characters");

    public static readonly ApiError KindCannotChanged = new("cohort.kind_cannot_changed", "kind cannot be changed");

    public static readonly ApiError StaticCohortDefinitionReplaceMembersInstead = new("cohort.static_cohort_definition_replace_members_instead", "A static cohort has no definition; replace its members instead");

    public static readonly ApiError CohortNotFound = new("cohort.not_found", "Cohort not found");

    public static readonly ApiError StaticCohortNotFound = new("static_cohort.not_found", "Static cohort not found");

    public static ApiError DeleteBlockedByFlags(IReadOnlyCollection<string> names) =>
        new("cohort.delete_blocked_by_flags", $"The cohort is used by {Plural("the feature flag", names)} {Quoted(names)}; remove the cohort condition first");

    public static ApiError UnknownAction(object? value) =>
        new("cohort.unknown_action", $"Unknown action: '{value}'");

    public static readonly ApiError PersonIdCharacters = new("cohort.person_id_characters", "person_id can be at most 200 characters");

    public static ApiError CohortBreakdownNeedsCohortIds(object? maxBreakdownCohorts) =>
        new("cohort.cohort_breakdown_needs_cohort_ids", $"A cohort breakdown needs 1-{maxBreakdownCohorts} cohort_ids");

    public static ApiError StaticCohortNeedsMembers(object? maxStaticMembers) =>
        new("cohort.static_cohort_needs_members", $"A static cohort needs 1-{maxStaticMembers} members");

    public static readonly ApiError MemberIdCharacters = new("cohort.member_id_characters", "Each member id can be at most 200 characters");

    public static ApiError UnknownActionName(object? action) =>
        new("cohort.unknown_action_name", $"Unknown action: '{action}'");

    public static ApiError UnknownEvent(object? name) =>
        new("cohort.unknown_event", $"Unknown event: '{name}'");

    public static ApiError UnknownProperty(object? name, object? scope) =>
        new("cohort.unknown_property", $"Unknown {scope} property: '{name}'");

    public static ApiError FilterOperatorNotAllowed(object? value) =>
        new("cohort.filter_operator_not_allowed", $"Filter operator is not supported: '{value}'");

    public static ApiError CalculationFailed(string name, long id) => new("cohort.calculation_failed", $"Cohort '{name}' ({id}) failed to calculate");

    public static ApiError StillCalculating(string name, long id) => new("cohort.not_ready", $"Cohort '{name}' ({id}) is still being calculated");

    public static ApiError UnknownCohortId(long id) => new("cohort.not_found", $"Cohort {id} not found");

    static string Plural(string noun, IReadOnlyCollection<string> names) => names.Count > 1 ? noun + "s" : noun;

    static string Quoted(IEnumerable<string> names) => string.Join(", ", names.Select(n => $"'{n}'"));
}
