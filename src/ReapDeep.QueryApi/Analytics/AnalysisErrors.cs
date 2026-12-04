using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Analytics;

public static class AnalysisErrors
{
    public static readonly ApiError SamplingMustBetween = new("analysis.sampling_must_between", "sampling must be between 0.01 and 1");

    public static readonly ApiError StepsMustContainItems = new("analysis.steps_must_contain_items", "steps must contain 2-8 items");

    public static readonly ApiError StepRequiresEvent = new("analysis.step_requires_event", "Each step requires an event");

    public static ApiError TooManyStepFilters(object? maxFilters) =>
        new("analysis.too_many_step_filters", $"At most {maxFilters} step filters per funnel");

    public static readonly ApiError WindowOutOfRange = new("analysis.window_out_of_range", "window_seconds must be between 1 second and 90 days");

    public static readonly ApiError DateRangeCompletedCurrentPeriod = new("analysis.date_range_completed_current_period", "The date range has no completed or current period");

    public static readonly ApiError PeriodsChooseLargerPeriod = new("analysis.periods_choose_larger_period", "At most 400 periods; choose a larger period");

    public static ApiError PeriodNotAllowed(object? value) =>
        new("analysis.period_not_allowed", $"period_days: {value}");

    public static ApiError RfmWindowNotAllowed(object? value) =>
        new("analysis.rfm_window_not_allowed", $"window_days: {value}");

    public static readonly ApiError EventActionRequired = new("analysis.event_action_required", "event or action is required");

    public static ApiError RangeMustCover(object? maxPeriods, object? interval) =>
        new("analysis.range_must_cover", $"The range must cover 1-{maxPeriods} {interval}s");

    public static ApiError FormulaMustCharacters(object? maxLength) =>
        new("analysis.formula_must_characters", $"formula must be 1-{maxLength} characters");

    public static readonly ApiError FormulaMissing = new("analysis.formula_missing", "formula: missing ')'");

    public static ApiError FormulaUnknownSeries(object? c, object? value) =>
        new("analysis.formula_unknown_series", $"formula: series {c} does not exist (use A-{value})");

    public static ApiError FormulaInvalidNumber(object? value) =>
        new("analysis.formula_invalid_number", $"formula: invalid number '{value}'");

    public static ApiError FormulaUnexpected(object? value) =>
        new("analysis.formula_unexpected", $"formula: unexpected '{value}'");

    public static readonly ApiError SeriesMustContainItems = new("analysis.series_must_contain_items", "series must contain 1-10 items");

    public static readonly ApiError SeriesRequiresEvent = new("analysis.series_requires_event", "Each series requires an event");

    public static ApiError InvalidMetric(object? metric, object? value) =>
        new("analysis.invalid_metric", $"Invalid metric: '{metric}' ({value})");

    public static ApiError MetricNeedsNumericEventProperty(object? metric) =>
        new("analysis.metric_needs_numeric_event_property", $"Metric '{metric}' needs a numeric event property");

    public static readonly ApiError TooManySeriesCohorts = new("analysis.too_many_series_cohorts", "series x cohorts can be at most 10");

    public static readonly ApiError FormulaUnexpectedEnd = new("analysis.formula_unexpected_end", "formula: unexpected end");
}
