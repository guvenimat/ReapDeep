using System.Globalization;
using ReapDeep.Destinations;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Destinations;

public static class DestinationEndpoints
{
    public static void MapDestinations(this RouteGroupBuilder api)
    {
        api.MapGet("/destinations", List).RequireUser();
        api.MapPost("/destinations", Create).RequireManager();
        api.MapGet("/destinations/{id:long}", Get).RequireUser();
        api.MapPatch("/destinations/{id:long}", Update).RequireManager();
        api.MapDelete("/destinations/{id:long}", Delete).RequireManager();
        api.MapPost("/destinations/{id:long}/pause", Pause).RequireManager();
        api.MapPost("/destinations/{id:long}/resume", Resume).RequireManager();
        api.MapPost("/destinations/{id:long}/test", Test).RequireManager();
        api.MapPost("/destinations/{id:long}/rotate-secret", Rotate).RequireManager();
        api.MapGet("/destinations/{id:long}/exports", Exports).RequireUser();
        api.MapPost("/destinations/{id:long}/exports/{day}", EnqueueExport).RequireManager();
    }

    static async Task<IResult> List(ProjectContext project, DestinationService destinations, CancellationToken ct) =>
        ApiResults.Ok(new DestinationsResponse(await destinations.ListAsync(project.ProjectId, ct)), AppJsonContext.Default.DestinationsResponse);

    static async Task<IResult> Create(DestinationBody req, ProjectContext project, DestinationService destinations, CancellationToken ct) =>
        ApiResults.Created(await destinations.CreateAsync(project, req, ct), AppJsonContext.Default.DestinationCreateResponse);

    static async Task<IResult> Get(long id, ProjectContext project, DestinationService destinations, CancellationToken ct) =>
        await destinations.GetAsync(project.ProjectId, id, ct) is { } row
            ? ApiResults.Ok(row, AppJsonContext.Default.DestinationRow)
            : ApiResults.NotFound(DestinationErrors.NotFound);

    static async Task<IResult> Update(long id, DestinationBody req, ProjectContext project, DestinationService destinations, CancellationToken ct) =>
        await destinations.UpdateAsync(project, id, req, ct) is { } row
            ? ApiResults.Ok(row, AppJsonContext.Default.DestinationRow)
            : ApiResults.NotFound(DestinationErrors.NotFound);

    static async Task<IResult> Delete(long id, ProjectContext project, DestinationService destinations, CancellationToken ct) =>
        await destinations.DeleteAsync(project, id, ct) ? Results.NoContent() : ApiResults.NotFound(DestinationErrors.NotFound);

    static async Task<IResult> Pause(long id, ProjectContext project, DestinationService destinations, CancellationToken ct) =>
        await destinations.SetStatusAsync(project, id, DestinationStatuses.Paused, clearFailure: false, ct) is { } row
            ? ApiResults.Ok(row, AppJsonContext.Default.DestinationRow)
            : ApiResults.NotFound(DestinationErrors.NotFound);

    static async Task<IResult> Resume(long id, ProjectContext project, DestinationService destinations, CancellationToken ct) =>
        await destinations.SetStatusAsync(project, id, DestinationStatuses.Active, clearFailure: true, ct) is { } row
            ? ApiResults.Ok(row, AppJsonContext.Default.DestinationRow)
            : ApiResults.NotFound(DestinationErrors.NotFound);

    static async Task<IResult> Test(long id, ProjectContext project, DestinationService destinations, CancellationToken ct) =>
        await destinations.TestAsync(project, id, ct) is { } result
            ? ApiResults.Ok(result, AppJsonContext.Default.DestinationTestResponse)
            : ApiResults.NotFound(DestinationErrors.NotFound);

    static async Task<IResult> Rotate(long id, ProjectContext project, DestinationService destinations, CancellationToken ct) =>
        await destinations.RotateSecretAsync(project, id, ct) is { } result
            ? ApiResults.Ok(result, AppJsonContext.Default.DestinationSecretResponse)
            : ApiResults.NotFound(DestinationErrors.NotFound);

    static async Task<IResult> Exports(long id, int? limit, ProjectContext project, DestinationService destinations, CancellationToken ct) =>
        await destinations.ListExportsAsync(project, id, limit ?? 50, ct) is { } rows
            ? ApiResults.Ok(new DestinationExportsResponse(rows), AppJsonContext.Default.DestinationExportsResponse)
            : ApiResults.NotFound(DestinationErrors.NotFound);

    static async Task<IResult> EnqueueExport(long id, string day, ProjectContext project, DestinationService destinations, CancellationToken ct)
    {
        if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return ApiResults.BadRequest(DestinationErrors.ExportDayInvalid);
        return await destinations.EnqueueExportAsync(project, id, parsed, ct) is { } result
            ? ApiResults.Accepted(result, AppJsonContext.Default.DestinationExportAcceptedResponse)
            : ApiResults.NotFound(DestinationErrors.NotFound);
    }
}
