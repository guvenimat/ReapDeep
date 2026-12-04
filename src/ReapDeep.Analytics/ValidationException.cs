using System.Diagnostics.CodeAnalysis;

namespace ReapDeep.Analytics;

public sealed record ApiError(string Code, string Message, string? Field = null);

public class ApiException(ApiError error) : Exception(error.Message)
{
    public ApiError Error { get; } = error;
}

public sealed class ValidationException(ApiError error) : ApiException(error);

public static class ValidationErrors
{
    public static ApiError Required(string field, int maxLength) =>
        new("validation.required", $"{field} is required (at most {maxLength} characters)", field);

    public static ApiError OutOfRange(string field, object min, object max) =>
        new("validation.out_of_range", $"{field} must be between {min} and {max}", field);

    public static ApiError NotAllowed(string field, IEnumerable<string> allowed) =>
        new("validation.not_allowed", $"{field}: {string.Join(" | ", allowed)}", field);
}

public static class Ensure
{
    public static void That([DoesNotReturnIf(false)] bool condition, ApiError error)
    {
        if (!condition) throw new ValidationException(error);
    }

    public static string NotBlank(string? value, string name, int maxLength = 200)
    {
        var trimmed = value?.Trim();
        That(trimmed is { Length: > 0 } && trimmed.Length <= maxLength, ValidationErrors.Required(name, maxLength));
        return trimmed;
    }

    public static T InRange<T>(T value, T min, T max, string name) where T : IComparable<T>
    {
        That(value.CompareTo(min) >= 0 && value.CompareTo(max) <= 0, ValidationErrors.OutOfRange(name, min, max));
        return value;
    }

    public static string OneOf(string? value, string name, params string[] allowed)
    {
        That(value is not null && allowed.Contains(value), ValidationErrors.NotAllowed(name, allowed));
        return value;
    }
}
