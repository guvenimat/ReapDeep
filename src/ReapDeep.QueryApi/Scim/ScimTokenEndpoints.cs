using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Scim;

public static class ScimTokenEndpoints
{
    public static void MapScimTokens(this RouteGroupBuilder api)
    {
        api.MapGet("/sso/scim-tokens", List).RequireOwner();
        api.MapPost("/sso/scim-tokens", Create).RequireOwner();
        api.MapDelete("/sso/scim-tokens/{id:long}", Revoke).RequireOwner();
    }

    static async Task<IResult> List(ProjectContext project, ScimService scim, CancellationToken ct)
    {
        var organizationId = await scim.OrganizationIdAsync(project.ProjectId, ct);
        return ApiResults.Ok(new ScimTokensResponse(await scim.ListTokensAsync(organizationId, ct)), AppJsonContext.Default.ScimTokensResponse);
    }

    static async Task<IResult> Create(CreateScimTokenRequest request, ProjectContext project, ScimService scim, CancellationToken ct)
    {
        var name = Ensure.NotBlank(request.Name, "name", 100);
        var organizationId = await scim.OrganizationIdAsync(project.ProjectId, ct);
        var (token, secret, limitReached) = await scim.CreateTokenAsync(organizationId, name, project.UserId!.Value, ct);
        return limitReached
            ? ApiResults.Conflict(ScimErrors.TokenLimitReached)
            : ApiResults.Created(new CreatedScimToken(token!, secret!), AppJsonContext.Default.CreatedScimToken);
    }

    static async Task<IResult> Revoke(long id, ProjectContext project, ScimService scim, CancellationToken ct)
    {
        var organizationId = await scim.OrganizationIdAsync(project.ProjectId, ct);
        return await scim.RevokeTokenAsync(organizationId, id, ct) ? Results.NoContent() : ApiResults.NotFound(ScimErrors.TokenNotFound);
    }
}
