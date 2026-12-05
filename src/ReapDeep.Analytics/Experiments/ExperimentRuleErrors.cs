using ReapDeep.Analytics;

namespace ReapDeep.Analytics.Experiments;

public static class ExperimentRuleErrors
{
    public static readonly ApiError ProbabilityOutOfRange = new("experiment.probability_out_of_range", "p must be between 0 and 1");

    public static ApiError TooManySecondaryMetrics(object? maxSecondaryMetrics) =>
        new("experiment.too_many_secondary_metrics", $"An experiment can have at most {maxSecondaryMetrics} secondary metrics");

    public static ApiError MetricFieldRequired(object? field) =>
        new("experiment.metric_field_required", $"{field} is required");

    public static ApiError MetricWindowOutOfRange(object? field) =>
        new("experiment.metric_window_out_of_range", $"{field}.window_seconds must be between 1 second and 90 days");

    public static ApiError StepsMustContainEvents(object? field, object? minSteps, object? maxSteps) =>
        new("experiment.steps_must_contain_events", $"{field}.steps must contain {minSteps}-{maxSteps} events");

    public static ApiError GoalIsExposureEvent(object? field, object? exposureEvent) =>
        new("experiment.goal_is_exposure_event", $"{field} cannot be the exposure event {exposureEvent}");

    public static readonly ApiError ExperimentNeedsFlagLeastTwoVariants = new("experiment.experiment_needs_flag_least_two_variants", "An experiment needs a flag with at least two variants");

    public static ApiError UnknownControlVariant(object? key, object? value) =>
        new("experiment.unknown_control_variant", $"control_variant '{key}' is not a variant of the flag ({value})");

    public static readonly ApiError NotStarted = new("experiment.not_started", "The experiment has not started yet");

    public static readonly ApiError StartsInFuture = new("experiment.starts_in_future", "The experiment starts in the future; there are no results yet");

    public static ApiError RangeTooLong(object? maxRangeDays) =>
        new("experiment.range_too_long", $"An experiment can be analysed over at most {maxRangeDays} days");

    public static readonly ApiError BothGroupsNeedLeastPerson = new("experiment.both_groups_need_least_person", "Both groups need at least one person");

    public static readonly ApiError ConversionsMustBetweenNumberPersons = new("experiment.conversions_must_between_number_persons", "Conversions must be between 0 and the number of persons");

    public static readonly ApiError BothGroupsNeedLeastTwoPersons = new("experiment.both_groups_need_least_two_persons", "Both groups need at least two persons");

    public static readonly ApiError VariancesCannotNegative = new("experiment.variances_cannot_negative", "Variances cannot be negative");

    public static readonly ApiError BaselineRateMustBetween = new("experiment.baseline_rate_must_between", "baseline_rate must be between 0 and 1");

    public static readonly ApiError RelativeLiftMustBetweenCannotZero = new("experiment.relative_lift_must_between_cannot_zero", "relative_lift must be between -100% and 1000% and cannot be zero");

    public static readonly ApiError AlphaMustBetween = new("experiment.alpha_must_between", "alpha must be between 0 and 1");

    public static readonly ApiError PowerMustBetween = new("experiment.power_must_between", "power must be between 0.5 and 1");

    public static readonly ApiError VariantsMustBetween = new("experiment.variants_must_between", "variants must be between 2 and 10");

    public static ApiError MetricFilterScope(string field) =>
        new("experiment.event_filters_only", $"{field}.filters must use event properties", $"{field}.filters");

    public static ApiError UnknownAnalysisMode(object? mode) =>
        new("experiment.unknown_analysis_mode", $"analysis.mode must be fixed or sequential, not '{mode}'", "analysis.mode");

    public static ApiError UnknownCorrection(object? correction) =>
        new("experiment.unknown_correction", $"analysis.correction must be none, holm or bh, not '{correction}'", "analysis.correction");

    public static ApiError MinimumEffectOutOfRange(object? min, object? max) =>
        new("experiment.minimum_effect_out_of_range", $"analysis.minimum_effect must be between {min} and {max}", "analysis.minimum_effect");
}
