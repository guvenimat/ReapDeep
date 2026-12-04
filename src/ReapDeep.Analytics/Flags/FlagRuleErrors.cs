using ReapDeep.Analytics;

namespace ReapDeep.Analytics.Flags;

public static class FlagRuleErrors
{
    public static readonly ApiError InvalidKey = new("flag.invalid_key", "key must be 1-100 characters: letters, digits, '-' and '_', starting with a letter or digit");

    public static ApiError MultivariateFlagNeedsVariants(object? minVariants, object? maxVariants) =>
        new("flag.multivariate_flag_needs_variants", $"A multivariate flag needs {minVariants}-{maxVariants} variants");

    public static readonly ApiError InvalidVariantKey = new("flag.invalid_variant_key", "variant key must be 1-50 characters: letters, digits, '-' and '_', starting with a letter or digit");

    public static ApiError DuplicateVariantKey(object? key) =>
        new("flag.duplicate_variant_key", $"Duplicate variant key: '{key}'");

    public static ApiError VariantPercentagesSum(object? sum) =>
        new("flag.variant_percentages_sum", $"Variant percentages must add up to 100 (got {sum})");

    public static ApiError TooManyConditions(object? maxConditions) =>
        new("flag.too_many_conditions", $"A flag can have at most {maxConditions} conditions");

    public static readonly ApiError ConditionCannotEmpty = new("flag.condition_cannot_empty", "A condition cannot be empty");

    public static ApiError CohortIdRequired(object? op) =>
        new("flag.cohort_id_required", $"'{op}' requires a cohort id as its value");

    public static ApiError ListValueRequired(object? op, object? property, object? maxListValues) =>
        new("flag.list_value_required", $"'{op}' on '{property}' requires an array of 1-{maxListValues} values");

    public static ApiError NumberRequired(object? op, object? property) =>
        new("flag.number_required", $"'{op}' on '{property}' requires a number");

    public static ApiError InvalidValueType(object? property) =>
        new("flag.invalid_value_type", $"Values of '{property}' must be strings, numbers or booleans");

    public static ApiError ValueTooLong(object? property, object? maxValueLength) =>
        new("flag.value_too_long", $"Values of '{property}' can be at most {maxValueLength} characters");

    public static ApiError ConditionRequiresValue(object? property) =>
        new("flag.condition_requires_value", $"Condition on '{property}' requires a value");
}
