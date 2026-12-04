using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Annotations;

public static class AnnotationErrors
{
    public static readonly ApiError FromAfterTo = new("annotation.from_after_to", "from must not be after to");

    public static ApiError RangeTooLong(object? maxRangeDays) =>
        new("annotation.range_too_long", $"The range can be at most {maxRangeDays} days");

    public static ApiError MustDateYyyyMmDd(object? name) =>
        new("annotation.must_date_yyyy_mm_dd", $"{name} must be a date (YYYY-MM-DD)");

    public static ApiError YearOutOfRange(object? name) =>
        new("annotation.year_out_of_range", $"{name} must be between 2000 and 2100");

    public static readonly ApiError AnnotationNotFound = new("annotation.not_found", "Annotation not found");
}
