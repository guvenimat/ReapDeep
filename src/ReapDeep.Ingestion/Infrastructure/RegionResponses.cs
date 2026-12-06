using System.Text.Json.Serialization;
using ReapDeep.Ingestion.Capture;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.Ingestion.Infrastructure;

public sealed record WrongRegionResponse(
    [property: JsonPropertyName("error")] string Error,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("region")] string Region,
    [property: JsonPropertyName("ingest_url")] string IngestUrl);

public static class RegionResponses
{
    public static IResult Misdirected(string region, RegionHost? host) =>
        Results.Json(Body(region, host), AppJsonContext.Default.WrongRegionResponse, statusCode: StatusCodes.Status421MisdirectedRequest);

    public static WrongRegionResponse Body(string region, RegionHost? host) =>
        new(IngestionErrors.WrongRegion.Message, IngestionErrors.WrongRegion.Code, region, host?.IngestUrl ?? "");
}
