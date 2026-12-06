using System.Text.Json;
using ReapDeep.Analytics;
using Microsoft.AspNetCore.Mvc;
using ReapDeep.Analytics.Flags;
using ReapDeep.Recommender.Infrastructure;
using ReapDeep.Recommender.Projects;
using ReapDeep.Recommender.Recommendations;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.Recommender.Flags;

public sealed record FlagsResponse(Dictionary<string, JsonElement> Flags);

public static class FlagsEndpoint
{
    const int MaxIdentityLength = 200;
    const int MaxPropertiesLength = 4000;
    const int MaxProperties = 50;
    static readonly JsonElement True = JsonDocument.Parse("true").RootElement.Clone();
    static readonly JsonElement False = JsonDocument.Parse("false").RootElement.Clone();

    const string BearerPrefix = "Bearer ";

    public static void MapFlags(this WebApplication app)
    {
        app.MapGet("/flags", Flags).RequireRateLimiting(HostingExtensions.PublicPolicy);
        app.MapGet("/flags/definitions", Definitions);
    }

    static IResult Definitions(HttpContext ctx, ProjectCache projects, FlagCache flags, RegionOptions regions)
    {
        if (!projects.IsLoaded || !flags.IsLoaded) return Error(StatusCodes.Status503ServiceUnavailable, RecommenderErrors.StartingUpTryAgainShortly);
        if (ctx.Request.Headers.Origin.Count > 0)
            return Error(StatusCodes.Status403Forbidden, RecommenderErrors.ServerKeysMustStayServerRequest);
        var header = ctx.Request.Headers.Authorization.ToString();
        if (!header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase) || !projects.TryGetProjectBySecret(header[BearerPrefix.Length..].Trim(), out var project))
            return Error(StatusCodes.Status401Unauthorized, RecommenderErrors.ServerKeyRequiredAuthorizationBearerSk);
        if (RegionGuard.IsMisdirected(project.DataRegion, regions.Current))
            return RegionResponses.Misdirected(project.DataRegion, regions.Host(project.DataRegion));
        ctx.Response.Headers.CacheControl = "private, no-store";
        return Results.Json(new FlagDefinitionsResponse([.. flags.Definitions(project.Id)]), AppJsonContext.Default.FlagDefinitionsResponse);
    }

    static IResult Flags(HttpContext ctx, ProjectCache projects, FlagCache flags, [FromQuery(Name = "api_key")] string? apiKey, string? identity,
        string? properties, RegionOptions regions)
    {
        if (!projects.IsLoaded || !flags.IsLoaded) return Error(StatusCodes.Status503ServiceUnavailable, RecommenderErrors.StartingUpTryAgainShortly);
        if (string.IsNullOrEmpty(apiKey) || !projects.TryGetProject(apiKey, out var project)) return Error(StatusCodes.Status401Unauthorized, RecommenderErrors.InvalidApiKey);
        if (RegionGuard.IsMisdirected(project.DataRegion, regions.Current))
            return RegionResponses.Misdirected(project.DataRegion, regions.Host(project.DataRegion));
        if (string.IsNullOrWhiteSpace(identity) || identity.Length > MaxIdentityLength)
            return Error(StatusCodes.Status400BadRequest, RecommenderErrors.IdentityRequired(MaxIdentityLength));
        if (ParseProperties(properties) is not { } props)
            return Error(StatusCodes.Status400BadRequest, RecommenderErrors.InvalidProperties(MaxPropertiesLength, MaxProperties));

        ctx.Response.Headers.CacheControl = "private, no-store";
        return Results.Json(new FlagsResponse(Evaluate(flags.Get(project.Id), identity, props, flags.Cohorts)), AppJsonContext.Default.FlagsResponse);
    }

    public static Dictionary<string, JsonElement> Evaluate(IReadOnlyList<CompiledFlag> flags, string identity, IReadOnlyDictionary<string, string> properties,
        IFlagCohorts? cohorts = null)
    {
        var result = new Dictionary<string, JsonElement>(flags.Count, StringComparer.Ordinal);
        foreach (var flag in flags)
        {
            var r = flag.Evaluate(identity, properties, cohorts);
            result[flag.Key] = !r.Enabled ? False : r.Variant is null ? True : JsonSerializer.SerializeToElement(r.Variant, AppJsonContext.Default.String);
        }
        return result;
    }

    public static Dictionary<string, string>? ParseProperties(string? json)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json)) return result;
        if (json.Length > MaxPropertiesLength) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                    result[p.Name] = FlagRules.Text(p.Value);
            }
            return result.Count <= MaxProperties ? result : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static IResult Error(int status, ApiError error) => Results.Json(ErrorResponse.From(error), AppJsonContext.Default.ErrorResponse, statusCode: status);
}
