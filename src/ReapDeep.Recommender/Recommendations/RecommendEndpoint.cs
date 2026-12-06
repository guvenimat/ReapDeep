using Microsoft.AspNetCore.Mvc;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Sql;
using ReapDeep.Recommender.Flags;
using ReapDeep.Recommender.Infrastructure;
using ReapDeep.Recommender.Projects;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.Recommender.Recommendations;

public sealed record RecommendResponse(string Model, string? ItemId, List<RecommendedItem> Items);
public sealed record ErrorResponse(string Error, string Code, string? Field = null)
{
    public static ErrorResponse From(ApiError error) => new(error.Message, error.Code, error.Field);
}
public sealed record HealthResponse(string Status);

public static class RecommendEndpoint
{
    const int DefaultLimit = 10;
    const int MaxLimit = 50;
    const int MaxIdLength = 200;
    const string Popular = RecommendationSql.Popular;

    public static void MapRecommend(this WebApplication app)
    {
        app.MapGet("/recommend", Recommend).RequireRateLimiting(HostingExtensions.PublicPolicy);
        app.MapGet("/healthz", (ProjectCache projects, RecommendationCache cache, FlagCache flags) => projects.IsLoaded && cache.IsLoaded && flags.IsLoaded
            ? Results.Json(new HealthResponse("ok"), AppJsonContext.Default.HealthResponse)
            : Results.Json(new HealthResponse("loading"), AppJsonContext.Default.HealthResponse, statusCode: StatusCodes.Status503ServiceUnavailable));
    }

    static async Task<IResult> Recommend(HttpContext ctx, ProjectCache projects, RecommendationCache cache, PersonHistoryStore histories,
        [FromQuery(Name = "api_key")] string? apiKey, string? model, [FromQuery(Name = "item_id")] string? itemId, string? category, int? limit,
        [FromQuery(Name = "distinct_id")] string? distinctId, long? expires, string? signature,
        [FromQuery(Name = "max_per_category")] int? maxPerCategory, string? fallback, RegionOptions regions, CancellationToken ct)
    {
        if (!projects.IsLoaded || !cache.IsLoaded) return Error(StatusCodes.Status503ServiceUnavailable, RecommenderErrors.StartingUpTryAgainShortly);
        if (string.IsNullOrEmpty(apiKey) || !projects.TryGetProject(apiKey, out var project)) return Error(StatusCodes.Status401Unauthorized, RecommenderErrors.InvalidApiKey);
        if (RegionGuard.IsMisdirected(project.DataRegion, regions.Current))
            return RegionResponses.Misdirected(project.DataRegion, regions.Host(project.DataRegion));
        var projectId = project.Id;

        var m = model ?? RecommendationSql.Popular;
        if (m != RecommendationSql.ForYou && !RecommendationSql.Models.Contains(m))
            return Error(StatusCodes.Status400BadRequest, RecommenderErrors.UnknownModel(string.Join(" | ", RecommendationSql.Models.Append(RecommendationSql.ForYou))));
        var needsItem = RecommendationSql.ItemModels.Contains(m);
        if (needsItem && string.IsNullOrWhiteSpace(itemId)) return Error(StatusCodes.Status400BadRequest, RecommenderErrors.ItemIdRequired(m));
        if (itemId?.Length > MaxIdLength || category?.Length > MaxIdLength || distinctId?.Length > MaxIdLength)
            return Error(StatusCodes.Status400BadRequest, RecommenderErrors.IdTooLong);
        var n = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        if (maxPerCategory is < 1 or > MaxLimit) return Error(StatusCodes.Status400BadRequest, RecommenderErrors.MaxPerCategoryOutOfRange(MaxLimit));
        if (fallback is not (null or Popular or CatalogSnapshot.Content)) return Error(StatusCodes.Status400BadRequest, RecommenderErrors.UnknownFallback(Popular, CatalogSnapshot.Content));
        var categoryFilter = string.IsNullOrWhiteSpace(category) ? null : category;

        if (m == RecommendationSql.ForYou)
        {
            if (string.IsNullOrWhiteSpace(distinctId) || expires is null || string.IsNullOrEmpty(signature))
                return Error(StatusCodes.Status400BadRequest, RecommenderErrors.DistinctIdExpiresSignatureRequired);
            if (projects.RecommendationSecret(projectId) is not { } secret)
                return Error(StatusCodes.Status403Forbidden, RecommenderErrors.PersonalizedRecommendationsEnabledProject);
            switch (PersonSignature.Verify(secret, distinctId, expires.Value, signature, DateTime.UtcNow))
            {
                case SignatureCheck.Invalid: return Error(StatusCodes.Status401Unauthorized, RecommenderErrors.InvalidSignature);
                case SignatureCheck.Expired: return Error(StatusCodes.Status401Unauthorized, RecommenderErrors.SignatureExpired);
                case SignatureCheck.TooLong: return Error(StatusCodes.Status400BadRequest, RecommenderErrors.ExpiresTooFar(PersonSignature.MaxLifetime.TotalMinutes));
            }
            var history = await histories.GetAsync(projectId, distinctId, ct);
            var personal = cache.Get(projectId).RecommendForPerson(history, categoryFilter, n, DateTime.UtcNow, maxPerCategory);
            ctx.Response.Headers.CacheControl = "private, no-store";
            return Results.Json(new RecommendResponse(m, null, personal), AppJsonContext.Default.RecommendResponse);
        }

        var items = cache.Get(projectId).Recommend(m, needsItem ? itemId : null, categoryFilter, n, maxPerCategory,
            fallback == CatalogSnapshot.Content);
        ctx.Response.Headers.CacheControl = "public, max-age=60";
        return Results.Json(new RecommendResponse(m, needsItem ? itemId : null, items), AppJsonContext.Default.RecommendResponse);
    }

    static IResult Error(int status, ApiError error) => Results.Json(ErrorResponse.From(error), AppJsonContext.Default.ErrorResponse, statusCode: status);
}
