using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.DataQuality;

public static class DataQualityErrors
{
    public static readonly ApiError EventNotFound = new("data_quality.event_not_found", "Event definition not found");
    public static readonly ApiError PropertyNotFound = new("data_quality.property_not_found", "Property definition not found");

    public static ApiError InvalidScope(object? scope) =>
        new("data_quality.invalid_scope", $"Invalid scope: {scope}");

    public static ApiError DescriptionTooLong(object? max) =>
        new("data_quality.description_too_long", $"description can be at most {max} characters");

    public static readonly ApiError SensitiveFindingNotFound = new("data_quality.sensitive_finding_not_found", "Sensitive data finding not found");

    public static readonly ApiError SensitiveDataScanRequired = new("data_quality.sensitive_data_scan_required", "sensitive_data_scan is required");
}
