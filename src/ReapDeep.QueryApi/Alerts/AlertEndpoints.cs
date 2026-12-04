using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Alerts;

public static class AlertEndpoints
{
    public static void MapAlerts(this RouteGroupBuilder api)
    {
        api.MapGet("/alerts", List).RequireUser();
        api.MapPost("/alerts", Create).RequireManager();
        api.MapPut("/alerts/{id:long}", Update).RequireManager();
        api.MapDelete("/alerts/{id:long}", Delete).RequireManager();
        api.MapPost("/alerts/{id:long}/check", Check).RequireManager();
        api.MapGet("/alerts/{id:long}/events", Events).RequireUser();
        api.MapPost("/alerts/{id:long}/events/{eventId:long}/retry", Retry).RequireManager();
        api.MapPost("/alerts/test", Test).RequireManager();
    }

    static async Task<IResult> Retry(long id, long eventId, ProjectContext project, AlertService service, CancellationToken ct)
    {
        var (row, error) = await service.RetryAsync(project, id, eventId, ct);
        if (row is not null) return ApiResults.Ok(row, AppJsonContext.Default.AlertEventRow);
        return error == AlertErrors.EventNotFound ? ApiResults.NotFound(error) : ApiResults.Conflict(error!);
    }

    static async Task<IResult> Test(AlertTestRequest req, ProjectContext project, AlertService service, CancellationToken ct) =>
        await service.SendTestAsync(project, req, ct) is { } result
            ? ApiResults.Ok(result, AppJsonContext.Default.AlertTestResponse)
            : ApiResults.NotFound(AlertErrors.AlertNotFound);

    static async Task<IResult> List(ProjectContext project, AlertRepository alerts, CancellationToken ct) =>
        ApiResults.Ok(new AlertsResponse((await alerts.ListAsync(project.ProjectId, ct)).Select(a => a.ToContract(project.CanManage)).ToList()),
            AppJsonContext.Default.AlertsResponse);

    static async Task<IResult> Create(AlertBody req, ProjectContext project, AlertService service, CancellationToken ct) =>
        ApiResults.Created(await service.CreateAsync(project, req, ct), AppJsonContext.Default.AlertRow);

    static async Task<IResult> Update(long id, AlertBody req, ProjectContext project, AlertService service, CancellationToken ct) =>
        await service.UpdateAsync(project, id, req, ct) is { } row
            ? ApiResults.Ok(row, AppJsonContext.Default.AlertRow)
            : ApiResults.NotFound(AlertErrors.AlertNotFound);

    static async Task<IResult> Delete(long id, ProjectContext project, AlertRepository alerts, CancellationToken ct) =>
        await alerts.DeleteAsync(project.ProjectId, id, ct) ? Results.NoContent() : ApiResults.NotFound(AlertErrors.AlertNotFound);

    static async Task<IResult> Check(long id, ProjectContext project, AlertService service, CancellationToken ct) =>
        await service.CheckNowAsync(project, id, ct) is { } result
            ? ApiResults.Ok(result, AppJsonContext.Default.AlertCheckResponse)
            : ApiResults.NotFound(AlertErrors.AlertNotFound);

    static async Task<IResult> Events(long id, ProjectContext project, AlertRepository alerts, CancellationToken ct) =>
        ApiResults.Ok(new AlertEventsResponse(await alerts.EventsAsync(project.ProjectId, id, ct)), AppJsonContext.Default.AlertEventsResponse);
}
