using Microsoft.AspNetCore.Mvc;
using ReapDeep.Analytics.Groups;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Groups;

public static class GroupEndpoints
{
    public static void MapGroups(this RouteGroupBuilder api)
    {
        api.MapGet("/groups", List);
        api.MapGet("/groups/detail", Get);
        api.MapDelete("/groups", Delete).RequireManager();
        api.MapGet("/group-types", Types);
        api.MapDelete("/group-types/{name}", DeleteType).RequireManager();
        api.MapPost("/group-types/{name}/restore", RestoreType).RequireManager();
    }

    static async Task<IResult> List(ProjectContext project, GroupService groups, [FromQuery(Name = "type")] string? type,
        [FromQuery(Name = "search")] string? search, [FromQuery(Name = "cursor")] string? cursor, CancellationToken ct) =>
        ApiResults.Ok(await groups.ListAsync(project, type, search, cursor, ct), AppJsonContext.Default.GroupsResponse);

    static async Task<IResult> Get(ProjectContext project, GroupService groups, [FromQuery(Name = "type")] string? type,
        [FromQuery(Name = "key")] string? key, CancellationToken ct) =>
        await groups.GetAsync(project, type, key, ct) is { } group
            ? ApiResults.Ok(group, AppJsonContext.Default.GroupDetail)
            : ApiResults.NotFound(GroupErrors.GroupNotFound(type, key));

    static async Task<IResult> Delete(ProjectContext project, GroupService groups, [FromQuery(Name = "type")] string? type,
        [FromQuery(Name = "key")] string? key, CancellationToken ct) =>
        await groups.DeleteAsync(project, type, key, ct)
            ? Results.NoContent()
            : ApiResults.NotFound(GroupErrors.GroupNotFound(type, key));

    static async Task<IResult> Types(ProjectContext project, GroupService groups, CancellationToken ct) =>
        ApiResults.Ok(await groups.TypesAsync(project, ct), AppJsonContext.Default.GroupTypesResponse);

    static async Task<IResult> DeleteType(ProjectContext project, GroupService groups, string name, CancellationToken ct) =>
        await groups.DeleteTypeAsync(project, name, ct) switch
        {
            GroupRepository.TypeChangeResult.Changed => Results.NoContent(),
            GroupRepository.TypeChangeResult.AlreadyDeleted => ApiResults.Conflict(GroupApiErrors.TypeAlreadyDeleted),
            _ => ApiResults.NotFound(GroupErrors.TypeNotFound(name)),
        };

    static async Task<IResult> RestoreType(ProjectContext project, GroupService groups, GroupsOptions options, string name,
        CancellationToken ct) =>
        await groups.RestoreTypeAsync(project, name, ct) switch
        {
            GroupRepository.TypeChangeResult.Changed => Results.NoContent(),
            GroupRepository.TypeChangeResult.NotDeleted => ApiResults.Conflict(GroupApiErrors.TypeNotDeleted),
            GroupRepository.TypeChangeResult.LimitReached => ApiResults.Conflict(GroupApiErrors.TypeLimitReached(options.MaxTypes)),
            _ => ApiResults.NotFound(GroupErrors.TypeNotFound(name)),
        };
}
