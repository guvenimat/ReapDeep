using ReapDeep.Analytics;

namespace ReapDeep.Analytics.Sql;

public static class QueryErrors
{
    public static readonly ApiError NoDistinctIdsToInsert = new("query.no_distinct_ids_to_insert", "No distinct_ids to insert");

    public static readonly ApiError NoDistinctIdsToLookUp = new("query.no_distinct_ids_to_look_up", "No distinct_ids to look up");

    public static ApiError InvalidPropertyName(object? property) =>
        new("query.invalid_property_name", $"Invalid property name: '{property}'");

    public static ApiError InvalidScopeEventPerson(object? scope) =>
        new("query.invalid_scope_event_person", $"Invalid scope: '{scope}' (event | person)");

    public static readonly ApiError FlagWithoutVariants = new("query.flag_without_variants", "The flag has no variants to analyse");

    public static ApiError UnknownModel(object? model, object? value) =>
        new("query.unknown_model", $"Unknown model: '{model}' ({value})");

    public static readonly ApiError RfmConditionNeedsLeastSegment = new("query.rfm_condition_needs_least_segment", "An RFM condition needs at least one segment");

    public static ApiError TooManyFilters(object? maxFilters) =>
        new("query.too_many_filters", $"At most {maxFilters} filters per query");

    public static readonly ApiError MustDateYyyyMmDdFormat = new("query.must_date_yyyy_mm_dd_format", "as_of must be a date in yyyy-MM-dd format");

    public static ApiError InvalidOpCohortFilter(object? op) =>
        new("query.invalid_op_cohort_filter", $"Invalid op for a cohort filter: '{op}' (in | not_in)");

    public static ApiError CohortFilterNeedsCohortIdProperty(object? property) =>
        new("query.cohort_filter_needs_cohort_id_property", $"Cohort filter needs a cohort id as property, got '{property}'");

    public static ApiError UnknownCohort(object? id) =>
        new("query.unknown_cohort", $"Unknown cohort: {id}");

    public static ApiError InvalidFilterOp(object? op) =>
        new("query.invalid_filter_op", $"Invalid op: '{op}' (eq, neq, contains, not_contains, in, is_set, is_not_set)");

    public static ApiError FilterRequiresValue(object? property) =>
        new("query.filter_requires_value", $"Filter on '{property}' requires a value");

    public static ApiError FilterRequiresArrayValues(object? property) =>
        new("query.filter_requires_array_values", $"'in' filter on '{property}' requires an array of 1-1000 values");

    public static readonly ApiError FilterValueMustStringNumberBoolean = new("query.filter_value_must_string_number_boolean", "Filter value must be a string, number or boolean");

    public static readonly ApiError DateMustBeforeDate = new("query.date_must_before_date", "date_from must be before date_to");

    public static ApiError DateRangeDays(object? maxDays) =>
        new("query.date_range_days", $"Date range can be at most {maxDays} days");

    public static ApiError InvalidDate(object? name, object? s) =>
        new("query.invalid_date", $"Invalid {name}: '{s}' (expected YYYY-MM-DD or ISO-8601)");

    public static ApiError TimeBucketsChooseLargerInterval(object? maxBuckets) =>
        new("query.time_buckets_choose_larger_interval", $"At most {maxBuckets} time buckets; choose a larger interval");
}
