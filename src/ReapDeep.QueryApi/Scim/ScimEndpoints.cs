using System.Text.Json;
using Microsoft.AspNetCore.Http;
using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Scim;

public static class ScimEndpoints
{
    public const string RateLimit = "scim";
    public const string ContentType = "application/scim+json; charset=utf-8";

    public static void MapScim(this WebApplication app)
    {
        var group = app.MapGroup("/scim/v2").RequireRateLimiting(RateLimit).AddEndpointFilter(RequireToken);
        group.MapGet("/Users", List);
        group.MapGet("/Users/{id:long}", Get);
        group.MapPost("/Users", Create);
        group.MapPut("/Users/{id:long}", Replace);
        group.MapPatch("/Users/{id:long}", Patch);
        group.MapDelete("/Users/{id:long}", Delete);
        group.MapGet("/ServiceProviderConfig", ServiceProviderConfig);
        group.MapGet("/ResourceTypes", ResourceTypes);
        group.MapGet("/Schemas", Schemas);
    }

    static async ValueTask<object?> RequireToken(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var ctx = context.HttpContext;
        if (ScimContext.GetRequest(ctx).Token is null)
        {
            ctx.Response.Headers.WWWAuthenticate = "Bearer";
            return Error(StatusCodes.Status401Unauthorized, ScimErrors.Unauthorized);
        }
        return await next(context);
    }

    static async Task<IResult> List(HttpContext ctx, ScimService service, CancellationToken ct)
    {
        ScimFilter? filter = null;
        var rawFilter = ctx.Request.Query["filter"].ToString();
        if (!string.IsNullOrWhiteSpace(rawFilter))
        {
            if (!ScimRules.TryParseFilter(rawFilter, out var parsed)) return Error(StatusCodes.Status400BadRequest, ScimErrors.InvalidFilter, ScimRules.InvalidFilter);
            filter = parsed;
        }
        if (!TryReadInt(ctx.Request.Query["startIndex"], out var startIndex) || !TryReadInt(ctx.Request.Query["count"], out var count))
            return Error(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, ScimRules.InvalidValue);
        var token = ScimContext.GetToken(ctx);
        var response = await service.ListAsync(token.OrganizationId, filter, startIndex, count, ct);
        return Json(response, ScimJsonContext.Default.ScimUsersResponse);
    }

    static async Task<IResult> Get(long id, HttpContext ctx, ScimService service, CancellationToken ct)
    {
        var token = ScimContext.GetToken(ctx);
        var result = await service.GetAsync(token.OrganizationId, id, ct);
        return result.Problem is { } problem ? Error(problem) : Json(result.User!, ScimJsonContext.Default.ScimUserResource);
    }

    static async Task<IResult> Create(HttpContext ctx, ScimService service, CancellationToken ct)
    {
        var (document, error) = await ReadJsonAsync(ctx);
        if (error is not null) return error;
        using (document)
        {
            var token = ScimContext.GetToken(ctx);
            var result = await service.CreateAsync(token.OrganizationId, document!.RootElement, ct);
            return result.Problem is { } problem ? Error(problem) : Json(result.User!, ScimJsonContext.Default.ScimUserResource, StatusCodes.Status201Created);
        }
    }

    static async Task<IResult> Replace(long id, HttpContext ctx, ScimService service, CancellationToken ct)
    {
        var (document, error) = await ReadJsonAsync(ctx);
        if (error is not null) return error;
        using (document)
        {
            var token = ScimContext.GetToken(ctx);
            var result = await service.ReplaceAsync(token.OrganizationId, id, document!.RootElement, ct);
            return result.Problem is { } problem ? Error(problem) : Json(result.User!, ScimJsonContext.Default.ScimUserResource);
        }
    }

    static async Task<IResult> Patch(long id, HttpContext ctx, ScimService service, CancellationToken ct)
    {
        var (document, error) = await ReadJsonAsync(ctx);
        if (error is not null) return error;
        using (document)
        {
            var token = ScimContext.GetToken(ctx);
            var result = await service.PatchAsync(token.OrganizationId, id, document!.RootElement, ct);
            return result.Problem is { } problem ? Error(problem) : Json(result.User!, ScimJsonContext.Default.ScimUserResource);
        }
    }

    static async Task<IResult> Delete(long id, HttpContext ctx, ScimService service, CancellationToken ct)
    {
        var token = ScimContext.GetToken(ctx);
        return await service.DeleteAsync(token.OrganizationId, id, ct) is { } problem ? Error(problem) : Results.NoContent();
    }

    static IResult ServiceProviderConfig(ScimOptions options) =>
        Json(ScimServiceProviderConfig.Create(options.MaxPageSize), ScimJsonContext.Default.ScimServiceProviderConfig);

    static IResult ResourceTypes() => Json(ScimResourceTypesResponse.Create(), ScimJsonContext.Default.ScimResourceTypesResponse);

    static IResult Schemas() => Json(ScimSchemasResponse.Create(), ScimJsonContext.Default.ScimSchemasResponse);

    static async Task<(JsonDocument? Document, IResult? Error)> ReadJsonAsync(HttpContext ctx)
    {
        var contentType = ctx.Request.ContentType ?? "";
        if (!contentType.StartsWith("application/scim+json", StringComparison.OrdinalIgnoreCase) &&
            !contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
            return (null, Error(StatusCodes.Status415UnsupportedMediaType, ScimErrors.UnsupportedContentType));
        if (ctx.Request.ContentLength > ScimRules.MaxBodyBytes) return (null, Error(StatusCodes.Status413PayloadTooLarge, ScimErrors.BodyTooLarge));
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await ctx.Request.Body.ReadAsync(chunk, ctx.RequestAborted)) > 0)
        {
            if (buffer.Length + read > ScimRules.MaxBodyBytes) return (null, Error(StatusCodes.Status413PayloadTooLarge, ScimErrors.BodyTooLarge));
            buffer.Write(chunk, 0, read);
        }
        try
        {
            return (JsonDocument.Parse(buffer.ToArray()), null);
        }
        catch (JsonException)
        {
            return (null, Error(StatusCodes.Status400BadRequest, ScimErrors.InvalidSyntax, ScimRules.InvalidSyntax));
        }
    }

    static bool TryReadInt(string? value, out int? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (!int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number)) return false;
        parsed = number;
        return true;
    }

    static IResult Json<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, int status = StatusCodes.Status200OK) =>
        Results.Json(value, type, contentType: ContentType, statusCode: status);

    static IResult Error(ScimProblem problem) => Error(problem.Status, problem.Error, problem.ScimType);

    static IResult Error(int status, ApiError error, string? scimType = null) =>
        Results.Json(ScimErrorBody.Create(status, error, scimType), ScimJsonContext.Default.ScimErrorBody, contentType: ContentType, statusCode: status);
}

public static class ScimContext
{
    const string ItemKey = nameof(ScimContext);

    public static ScimRequestContext GetRequest(HttpContext ctx) =>
        ctx.Items[ItemKey] as ScimRequestContext ?? throw new InvalidOperationException("SCIM request context is missing");

    public static ScimRequestContext? TryGetRequest(HttpContext ctx) => ctx.Items[ItemKey] as ScimRequestContext;

    public static ScimRepository.ScimTokenRecord GetToken(HttpContext ctx) =>
        GetRequest(ctx).Token ?? throw new InvalidOperationException("SCIM token context is missing");

    public static void SetRequest(HttpContext ctx, ScimRequestContext request) => ctx.Items[ItemKey] = request;
}
