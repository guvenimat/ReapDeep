using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Infrastructure;

public sealed record ErrorResponse(string Error, string Code, string? Field = null)
{
    public static ErrorResponse From(ApiError error) => new(error.Message, error.Code, error.Field);
}

public static class ApiResults
{
    public static IResult Ok<T>(T value, JsonTypeInfo<T> type) => Results.Json(value, type);

    public static IResult Created<T>(T value, JsonTypeInfo<T> type) => Results.Json(value, type, statusCode: StatusCodes.Status201Created);

    public static IResult Accepted<T>(T value, JsonTypeInfo<T> type) => Results.Json(value, type, statusCode: StatusCodes.Status202Accepted);

    public static IResult Error(int status, ApiError error) =>
        Results.Json(ErrorResponse.From(error), AppJsonContext.Default.ErrorResponse, statusCode: status);

    public static IResult BadRequest(ApiError error) => Error(StatusCodes.Status400BadRequest, error);

    public static IResult Unauthorized(ApiError error) => Error(StatusCodes.Status401Unauthorized, error);

    public static IResult Forbidden(ApiError error) => Error(StatusCodes.Status403Forbidden, error);

    public static IResult NotFound(ApiError error) => Error(StatusCodes.Status404NotFound, error);

    public static IResult Conflict(ApiError error) => Error(StatusCodes.Status409Conflict, error);
}

public static class JsonText
{
    public static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
