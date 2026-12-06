using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.DataQuality;

public static class DataQualityEndpoints
{
    const int MaxDescriptionLength = 500;

    public static void MapDataQuality(this RouteGroupBuilder api)
    {
        api.MapPut("/definitions/events/{name}/description", PutEventDescription).RequireEditor();
        api.MapPut("/definitions/properties/{scope}/{name}/description", PutPropertyDescription).RequireEditor();
        api.MapGet("/data-quality/schema", Schema);
        api.MapGet("/data-quality/sensitive", Sensitive);
        api.MapDelete("/data-quality/sensitive/{id:long}", Dismiss).RequireEditor();
    }

    static async Task<IResult> PutEventDescription(string name, DefinitionDescriptionBody req, ProjectContext project,
        DataQualityRepository definitions, CancellationToken ct)
    {
        var description = Clean(req.Description);
        return await definitions.UpdateEventDescriptionAsync(project.ProjectId, Ensure.NotBlank(name, "name", 200), description, ct)
            ? Results.NoContent()
            : ApiResults.NotFound(DataQualityErrors.EventNotFound);
    }

    static async Task<IResult> PutPropertyDescription(string scope, string name, DefinitionDescriptionBody req, ProjectContext project,
        DataQualityRepository definitions, CancellationToken ct)
    {
        var normalizedScope = Ensure.OneOf(scope, "scope", "event", "person");
        var description = Clean(req.Description);
        return await definitions.UpdatePropertyDescriptionAsync(project.ProjectId, normalizedScope, Ensure.NotBlank(name, "name", 200), description, ct)
            ? Results.NoContent()
            : ApiResults.NotFound(DataQualityErrors.PropertyNotFound);
    }

    static async Task<IResult> Schema(ProjectContext project, DataQualityRepository definitions, CancellationToken ct) =>
        ApiResults.Ok(await definitions.GetSchemaAsync(project.ProjectId, DateTime.UtcNow.AddDays(-90), ct), AppJsonContext.Default.SchemaReport);

    static async Task<IResult> Sensitive(ProjectContext project, DataQualityRepository definitions, CancellationToken ct) =>
        ApiResults.Ok(new SensitiveFindingsResponse(await definitions.SensitiveAsync(project.ProjectId, ct)),
            AppJsonContext.Default.SensitiveFindingsResponse);

    static async Task<IResult> Dismiss(long id, ProjectContext project, DataQualityRepository definitions, CancellationToken ct) =>
        await definitions.DismissSensitiveAsync(project.ProjectId, id, ct)
            ? Results.NoContent()
            : ApiResults.NotFound(DataQualityErrors.SensitiveFindingNotFound);

    static string Clean(string? description)
    {
        var text = new string((description ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        Ensure.That(text.Length <= MaxDescriptionLength, DataQualityErrors.DescriptionTooLong(MaxDescriptionLength));
        return text;
    }
}
