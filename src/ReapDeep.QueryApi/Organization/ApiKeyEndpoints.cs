using System.Security.Cryptography;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Organization;

public static class ApiKeyEndpoints
{
    const string ReadKeyPrefix = "rk_";
    const string CatalogKeyPrefix = "ck_";
    const string ServerKeyPrefix = "sk_";
    const int VisiblePrefixLength = 7;

    public static void MapApiKeys(this RouteGroupBuilder api)
    {
        api.MapGet("/api-keys", List).RequireManager();
        api.MapPost("/api-keys", Create).RequireManager();
        api.MapDelete("/api-keys/{id:long}", Revoke).RequireManager();
    }

    static async Task<IResult> List(ProjectContext project, ApiKeyRepository keys, CancellationToken ct) =>
        ApiResults.Ok(new ApiKeysResponse(await keys.ListAsync(project.ProjectId, ct)), AppJsonContext.Default.ApiKeysResponse);

    static async Task<IResult> Create(CreateApiKeyRequest req, ProjectContext project, ApiKeyRepository keys, CancellationToken ct)
    {
        var name = Ensure.NotBlank(req.Name, "name", 100);
        var scope = Ensure.OneOf(req.Scope ?? KeyScopes.Read, "scope", KeyScopes.All);
        var prefix = scope switch { KeyScopes.CatalogWrite => CatalogKeyPrefix, KeyScopes.Server => ServerKeyPrefix, _ => ReadKeyPrefix };
        var key = prefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(scope == KeyScopes.Server ? 24 : 16));
        var row = await keys.CreateAsync(project.ProjectId, name, scope, key[..VisiblePrefixLength], ApiKeyAuthenticator.HashKey(key), project.UserId!.Value, ct);
        return ApiResults.Created(new CreatedApiKey(row, key), AppJsonContext.Default.CreatedApiKey);
    }

    static async Task<IResult> Revoke(long id, ProjectContext project, ApiKeyRepository keys, ApiKeyAuthenticator authenticator, CancellationToken ct)
    {
        if (await keys.RevokeAsync(project.ProjectId, id, ct) is not { } hash) return ApiResults.NotFound(OrganizationErrors.ApiKeyNotFound);
        await authenticator.InvalidateAsync(hash);
        return Results.NoContent();
    }
}
