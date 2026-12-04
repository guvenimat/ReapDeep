using ReapDeep.Analytics;

namespace ReapDeep.Analytics.Cohorts;

public static class CohortRuleErrors
{
    public static ApiError GroupCount(object? maxGroups) =>
        new("cohort.group_count", $"A cohort needs 1-{maxGroups} groups");

    public static ApiError TooManyConditions(object? maxConditions) =>
        new("cohort.too_many_conditions", $"A cohort can have at most {maxConditions} conditions");

    public static readonly ApiError GroupNeedsLeastCondition = new("cohort.group_needs_least_condition", "Each group needs at least one condition");

    public static readonly ApiError GroupNeedsPerformedEventPersonProperty = new("cohort.group_needs_performed_event_person_property", "Each group needs a performed_event, person_property, rfm_segment or funnel condition; not_performed_event alone has no population");

    public static readonly ApiError ActionNeedsEventCondition = new("cohort.action_needs_event_condition", "action is only supported on performed_event and not_performed_event conditions");

    public static ApiError ConditionRequiresOp(object? property) =>
        new("cohort.condition_requires_op", $"Condition on '{property}' requires op");

    public static readonly ApiError RfmSegmentConditionNeedsLeastSegment = new("cohort.rfm_segment_condition_needs_least_segment", "An rfm_segment condition needs at least one segment");

    public static ApiError RfmWindowNotAllowed(object? value) =>
        new("cohort.rfm_window_not_allowed", $"within_days of an rfm_segment condition: {value}");

    public static ApiError FunnelConditionNeedsSteps(object? maxFunnelSteps) =>
        new("cohort.funnel_condition_needs_steps", $"A funnel condition needs 2-{maxFunnelSteps} steps");

    public static readonly ApiError FunnelWindowOutOfRange = new("cohort.funnel_window_out_of_range", "window_seconds of a funnel condition must be between 60 seconds and 90 days");

    public static ApiError WithinDaysMustBetween(object? maxWithinDays) =>
        new("cohort.within_days_must_between", $"within_days must be between 1 and {maxWithinDays}");

    public static readonly ApiError StepFiltersPerStep = new("cohort.step_filters_per_step", "step_filters must have one entry per step");

    public static readonly ApiError ActionTooLong = new("cohort.action_too_long", "action can be at most 100 characters");

    public static ApiError TooManyConditionFilters(object? maxConditionFilters) =>
        new("cohort.too_many_condition_filters", $"A condition can have at most {maxConditionFilters} filters");

    public static ApiError FunnelStepOutOfRange(string outcome, int min, int max) =>
        new("cohort.funnel_step_out_of_range", $"step of a {outcome} funnel condition: {min}-{max}");

    public static readonly ApiError FunnelStepFilterScope = new("cohort.event_filters_only", "Filters inside a funnel step must use event properties");

    public static readonly ApiError PerformedEventFilterScope = new("cohort.event_filters_only", "Filters inside a performed_event condition must use event properties");
}
