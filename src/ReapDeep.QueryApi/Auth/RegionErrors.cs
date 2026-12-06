using ReapDeep.Analytics;
using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.QueryApi.Auth;

public static class RegionErrors
{
    public static readonly ApiError ProjectWrongRegion = new("project.wrong_region",
        "This project's data is in another region; use the dashboard and ingestion hosts in this response");
}

public sealed record RegionErrorBody(string Code, string Message);
public sealed record WrongRegionResponse(RegionErrorBody Error, string Region, string DashboardUrl, string IngestUrl);

public static class RegionResponses
{
    public static IResult Misdirected(string region, RegionHost? host) =>
        Results.Json(Body(region, host), AppJsonContext.Default.WrongRegionResponse, statusCode: StatusCodes.Status421MisdirectedRequest);

    public static WrongRegionResponse Body(string region, RegionHost? host) =>
        new(new RegionErrorBody(RegionErrors.ProjectWrongRegion.Code, RegionErrors.ProjectWrongRegion.Message),
            region, host?.DashboardUrl ?? "", host?.IngestUrl ?? "");
}
