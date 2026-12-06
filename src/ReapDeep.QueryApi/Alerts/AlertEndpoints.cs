using System.Text.Json;
using System.Text.Json.Nodes;
using ReapDeep.Analytics.RootCause;
using ReapDeep.QueryApi.Ai;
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
        api.MapGet("/alerts/{id:long}/events/{eventId:long}/root-cause", RootCause).RequireUser();
        api.MapPost("/alerts/{id:long}/events/{eventId:long}/root-cause/explain", ExplainRootCause).RequireEditor();
        api.MapPost("/alerts/{id:long}/events/{eventId:long}/retry", Retry).RequireManager();
        api.MapPost("/alerts/test", Test).RequireManager();
    }

    static async Task<IResult> RootCause(long id, long eventId, ProjectContext project, RootCauseRepository rootCauses, CancellationToken ct)
    {
        var row = await rootCauses.GetAsync(project.ProjectId, id, eventId, ct);
        return row is null
            ? ApiResults.NotFound(AlertErrors.RootCauseNotFound)
            : ApiResults.Ok(new RootCauseResponse(row.Status, ParseResult(row.Result), row.Error, row.CreatedAt),
                AppJsonContext.Default.RootCauseResponse);
    }

    static async Task<IResult> ExplainRootCause(long id, long eventId, ProjectContext project, AlertRepository alerts,
        RootCauseRepository rootCauses, AiGateway ai, CancellationToken ct)
    {
        var alert = await alerts.GetAsync(project.ProjectId, id, ct);
        if (alert is null) return ApiResults.NotFound(AlertErrors.AlertNotFound);
        var row = await rootCauses.GetAsync(project.ProjectId, id, eventId, ct);
        if (row is null) return ApiResults.NotFound(AlertErrors.RootCauseNotFound);
        if (row.Status != RootCauseService.Ready || ParseResult(row.Result) is not { } result)
            return ApiResults.Conflict(AlertErrors.RootCauseNotReady(row.Status));

        var data = new JsonObject
        {
            ["alert"] = new JsonObject
            {
                ["name"] = alert.Name, ["condition"] = alert.Condition, ["threshold"] = alert.Threshold,
                ["window"] = alert.WindowUnit, ["metric"] = alert.Metric,
            },
            ["computed_root_cause"] = JsonSerializer.SerializeToNode(result, AppJsonContext.Default.RootCauseResult),
        };
        var reply = await ai.AskAsync(project, AiFeatures.InsightExplain, AiTasks.RootCause, $"""
            Task: explain why this trend alert fired. "computed_root_cause" contains current and baseline totals,
            per-dimension segment counts, contribution to the total delta, share changes and Bonferroni significance.
            Name the top segments and their contribution. Say when a segment is not statistically significant.
            Do not claim causes beyond these numbers; do not recompute or invent values. Suggest what to check next.
            {AiEndpoints.AnswerSchema}
            """, data, null, ct);
        return ApiResults.Ok(AiParse.Answer(reply), AppJsonContext.Default.AiAnswer);
    }

    static RootCauseResult? ParseResult(string? json) =>
        json is null ? null : JsonSerializer.Deserialize(json, AppJsonContext.Default.RootCauseResult);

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
