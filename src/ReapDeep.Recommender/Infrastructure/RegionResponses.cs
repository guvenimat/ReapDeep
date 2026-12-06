using ReapDeep.Recommender.Recommendations;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.Recommender.Infrastructure;

public sealed record WrongRegionResponse(string Error, string Code, string Region, string RecommenderUrl);

public static class RegionResponses
{
    public static IResult Misdirected(string region, RegionHost? host) =>
        Results.Json(Body(region, host), AppJsonContext.Default.WrongRegionResponse, statusCode: StatusCodes.Status421MisdirectedRequest);

    public static WrongRegionResponse Body(string region, RegionHost? host) =>
        new(RecommenderErrors.WrongRegion.Message, RecommenderErrors.WrongRegion.Code, region, host?.RecommenderUrl ?? "");
}
