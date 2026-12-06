using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Cohorts;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Flags;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Cohorts;

public static class CohortEndpoints
{
    const int DefaultPersonsLimit = 50;
    const int MaxPersonsLimit = 200;

    public static void MapCohorts(this RouteGroupBuilder api)
    {
        api.MapGet("/cohorts", List);
        api.MapGet("/cohorts/{id:long}", Get);
        api.MapGet("/cohorts/{id:long}/persons", Persons);
        api.MapGet("/cohorts/{id:long}/usage", Usage);
        api.MapGet("/persons/{personId}/cohorts", PersonCohorts);
        api.MapPost("/cohorts", Create).RequireEditor();
        api.MapPost("/cohorts/preview", Preview).RequireUser();
        api.MapPut("/cohorts/{id:long}", Update).RequireEditor();
        api.MapPut("/cohorts/{id:long}/members", ReplaceMembers).RequireEditor();
        api.MapPost("/cohorts/{id:long}/recalculate", Recalculate).RequireEditor();
        api.MapDelete("/cohorts/{id:long}", Delete).RequireEditor();
    }

    static async Task<IResult> List(ProjectContext project, CohortRepository cohorts, CancellationToken ct) =>
        ApiResults.Ok(new CohortsResponse(await cohorts.ListAsync(project.ProjectId, ct)), AppJsonContext.Default.CohortsResponse);

    static async Task<IResult> Get(long id, ProjectContext project, CohortRepository cohorts, CancellationToken ct) =>
        await cohorts.GetAsync(project.ProjectId, id, ct) is { } c
            ? ApiResults.Ok(c.Row, AppJsonContext.Default.CohortRow)
            : ApiResults.NotFound(CohortErrors.CohortNotFound);

    static async Task<IResult> Persons(long id, ProjectContext project, CohortService service, string? cursor, int? limit, CancellationToken ct) =>
        await service.PersonsAsync(project, id, cursor, Math.Clamp(limit ?? DefaultPersonsLimit, 1, MaxPersonsLimit), ct) is { } page
            ? ApiResults.Ok(page, AppJsonContext.Default.CohortPersonsResponse)
            : ApiResults.NotFound(CohortErrors.CohortNotFound);

    static async Task<IResult> PersonCohorts(string personId, ProjectContext project, CohortService service, CancellationToken ct) =>
        ApiResults.Ok(await service.OfPersonAsync(project, personId, ct), AppJsonContext.Default.PersonCohortsResponse);

    static async Task<IResult> Usage(long id, ProjectContext project, CohortRepository cohorts, FlagRepository flags, CancellationToken ct) =>
        await cohorts.GetAsync(project.ProjectId, id, ct) is null
            ? ApiResults.NotFound(CohortErrors.CohortNotFound)
            : ApiResults.Ok(new CohortUsageResponse(await cohorts.UsageAsync(project.ProjectId, id, ct),
                await flags.NamesUsingCohortAsync(project.ProjectId, id, ct)), AppJsonContext.Default.CohortUsageResponse);

    static async Task<IResult> Preview(CohortPreviewRequest req, ProjectContext project, CohortService service, CancellationToken ct) =>
        ApiResults.Ok(await service.PreviewAsync(project, req.Definition, ct), AppJsonContext.Default.CohortPreviewResponse);

    static async Task<IResult> Create(CohortBody req, ProjectContext project, CohortRepository cohorts, CohortService service, CancellationToken ct)
    {
        var name = Ensure.NotBlank(req.Name, "name");
        var description = req.Description?.Trim() ?? "";
        Ensure.That(description.Length <= 1000, CohortErrors.DescriptionCharacters);
        var kind = Ensure.OneOf(req.Kind ?? CohortKinds.Dynamic, "kind", CohortKinds.All);

        var (definition, actionNames) = kind == CohortKinds.Dynamic
            ? await DefinitionJsonAsync(project, req.Definition, service, ct)
            : ("{}", (string[])[]);
        var members = kind == CohortKinds.Dynamic ? (IReadOnlyList<string>)[] : await service.StaticMembersAsync(project, req.Members, ct);
        var row = await cohorts.CreateAsync(project.ProjectId, name, description, kind, definition, actionNames, members, project.UserId!.Value, ct);
        return ApiResults.Created(row, AppJsonContext.Default.CohortRow);
    }

    static async Task<IResult> Update(long id, CohortBody req, ProjectContext project, CohortRepository cohorts, CohortService service, CancellationToken ct)
    {
        if (await cohorts.GetAsync(project.ProjectId, id, ct) is not { } existing) return ApiResults.NotFound(CohortErrors.CohortNotFound);
        Ensure.That(req.Kind is null || req.Kind == existing.Row.Kind, CohortErrors.KindCannotChanged);
        Ensure.That(req.Definition is null || existing.Row.Kind == CohortKinds.Dynamic, CohortErrors.StaticCohortDefinitionReplaceMembersInstead);

        var name = req.Name is null ? null : Ensure.NotBlank(req.Name, "name");
        var description = req.Description?.Trim();
        Ensure.That(description is null || description.Length <= 1000, CohortErrors.DescriptionCharacters);
        string? definition = null;
        string[] actionNames = [];
        if (req.Definition is not null) (definition, actionNames) = await DefinitionJsonAsync(project, req.Definition, service, ct);
        return await cohorts.UpdateAsync(project.ProjectId, id, name, description, definition, actionNames, ct) is { } row
            ? ApiResults.Ok(row, AppJsonContext.Default.CohortRow)
            : ApiResults.NotFound(CohortErrors.CohortNotFound);
    }

    static async Task<IResult> ReplaceMembers(long id, CohortMembersBody req, ProjectContext project, CohortRepository cohorts, CohortService service,
        CancellationToken ct)
    {
        var members = await service.StaticMembersAsync(project, req.Members, ct);
        return await cohorts.ReplaceMembersAsync(project.ProjectId, id, members, ct) && await cohorts.GetAsync(project.ProjectId, id, ct) is { } c
            ? ApiResults.Ok(c.Row, AppJsonContext.Default.CohortRow)
            : ApiResults.NotFound(CohortErrors.StaticCohortNotFound);
    }

    static async Task<IResult> Recalculate(long id, ProjectContext project, CohortRepository cohorts, CancellationToken ct) =>
        await cohorts.RecalculateAsync(project.ProjectId, id, ct) && await cohorts.GetAsync(project.ProjectId, id, ct) is { } c
            ? ApiResults.Accepted(c.Row, AppJsonContext.Default.CohortRow)
            : ApiResults.NotFound(CohortErrors.CohortNotFound);

    static async Task<IResult> Delete(long id, ProjectContext project, CohortRepository cohorts, CancellationToken ct)
    {
        var result = await cohorts.DeleteUnlessTargetedAsync(project.ProjectId, id, ct);
        if (!result.Found) return ApiResults.NotFound(CohortErrors.CohortNotFound);
        if (result.BlockingFlags.Count > 0)
            return ApiResults.Conflict(CohortErrors.DeleteBlockedByFlags(result.BlockingFlags));
        return Results.NoContent();
    }

    static async Task<(string Json, string[] Actions)> DefinitionJsonAsync(ProjectContext project, CohortDefinition? definition, CohortService service,
        CancellationToken ct)
    {
        var normalized = await service.NormalizeAsync(project, definition, ct);
        await service.ValidateReferencesAsync(project, normalized, ct);
        var actions = normalized.Groups!.SelectMany(g => g.Conditions!)
            .Where(c => c.Action is { Length: > 0 }).Select(c => c.Action!)
            .Distinct(StringComparer.Ordinal).ToArray();
        return (JsonSerializer.Serialize(normalized, CohortJsonContext.Default.CohortDefinition), actions);
    }
}
