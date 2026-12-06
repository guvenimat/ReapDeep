using Dapper;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Actions;

public sealed record ActionBody(string? Name, string? Description, List<string>? Events);
public sealed record ActionRow(long Id, string Name, string Description, List<string> Events, string? CreatedBy, DateTime UpdatedAt);
public sealed record ActionsResponse(List<ActionRow> Actions);

public static class ActionEndpoints
{
    public const int MaxEvents = 20;
    const int MaxActions = 200;

    public static void MapActions(this RouteGroupBuilder api)
    {
        api.MapGet("/actions", List);
        api.MapPost("/actions", Create).RequireEditor();
        api.MapPut("/actions/{id:long}", Update).RequireEditor();
        api.MapDelete("/actions/{id:long}", Delete).RequireEditor();
    }

    static async Task<IResult> List(ProjectContext project, ActionRepository actions, CancellationToken ct) =>
        ApiResults.Ok(new ActionsResponse(await actions.ListAsync(project.ProjectId, ct)), AppJsonContext.Default.ActionsResponse);

    static async Task<IResult> Create(ActionBody req, ProjectContext project, ActionRepository actions, CancellationToken ct)
    {
        var (name, description, events) = Validate(req);
        Ensure.That(await actions.CountAsync(project.ProjectId, ct) < MaxActions, ActionErrors.TooManyActions(MaxActions));
        return await actions.CreateAsync(project.ProjectId, name, description, events, project.UserId!.Value, ct) is { } row
            ? ApiResults.Created(row, AppJsonContext.Default.ActionRow)
            : ApiResults.Conflict(ActionErrors.NameTaken(name));
    }

    static async Task<IResult> Update(long id, ActionBody req, ProjectContext project, ActionRepository actions, CancellationToken ct)
    {
        var (name, description, events) = Validate(req);
        var change = await actions.UpdateUnlessRenamingUsedAsync(project.ProjectId, id, name, description, events, ct);
        if (!change.Found) return ApiResults.NotFound(ActionErrors.ActionNotFound);
        if (change.NameTaken) return ApiResults.Conflict(ActionErrors.NameTaken(name));
        if (change.BlockingCohorts is { Count: > 0 } users)
            return ApiResults.Conflict(ActionErrors.RenameBlockedByCohorts(users));
        return ApiResults.Ok(change.Row!, AppJsonContext.Default.ActionRow);
    }

    static async Task<IResult> Delete(long id, ProjectContext project, ActionRepository actions, CancellationToken ct)
    {
        var change = await actions.DeleteUnlessUsedAsync(project.ProjectId, id, ct);
        if (!change.Found) return ApiResults.NotFound(ActionErrors.ActionNotFound);
        if (change.BlockingCohorts is { Count: > 0 } names)
            return ApiResults.Conflict(ActionErrors.DeleteBlockedByCohorts(names));
        return Results.NoContent();
    }

    static (string Name, string Description, string[] Events) Validate(ActionBody req)
    {
        var name = Ensure.NotBlank(req.Name, "name", 100);
        var description = req.Description?.Trim() ?? "";
        Ensure.That(description.Length <= 500, ActionErrors.DescriptionCharacters);
        var events = (req.Events ?? []).Select(e => Ensure.NotBlank(e, "events", 200)).Distinct(StringComparer.Ordinal).ToArray();
        Ensure.That(events.Length is >= 1 and <= MaxEvents, ActionErrors.EventsMustContainEventNames(MaxEvents));
        return (name, description, events);
    }
}
