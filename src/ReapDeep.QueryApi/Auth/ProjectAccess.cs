using ReapDeep.Analytics;
using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.QueryApi.Auth;

public sealed class ProjectAccessMetadata
{
    public static readonly ProjectAccessMetadata Instance = new();
}

public sealed class AnyRegionMetadata
{
    public static readonly AnyRegionMetadata Instance = new();
}

public sealed class CatalogEndpointMetadata
{
    public static readonly CatalogEndpointMetadata Instance = new();
}

public enum EndpointAccess
{
    Project,
    AnyUser,
    Editor,
    Manager,
    Owner,
    CatalogRead,
    CatalogWrite,
}

public sealed record EndpointAccessMetadata(EndpointAccess Access);

public sealed class ProjectAccessMiddleware(RequestDelegate next, ApiKeyAuthenticator apiKeys, SessionService sessions, RegionOptions regions)
{
    public const string ProjectHeader = "X-Project-Id";

    public async Task InvokeAsync(HttpContext ctx)
    {
        if (ctx.GetEndpoint()?.Metadata.GetMetadata<ProjectAccessMetadata>() is null)
        {
            await next(ctx);
            return;
        }

        var (project, error) = await ResolveAsync(ctx);
        if (project is null)
        {
            await error!.ExecuteAsync(ctx);
            return;
        }
        if (project.KeyScope == KeyScopes.CatalogWrite && ctx.GetEndpoint()?.Metadata.GetMetadata<CatalogEndpointMetadata>() is null)
        {
            await ApiResults.Forbidden(AuthErrors.CatalogWriteKeyUsedCatalogEndpoints).ExecuteAsync(ctx);
            return;
        }
        if (project.KeyScope == KeyScopes.Server)
        {
            await ApiResults.Forbidden(AuthErrors.ServerKeyWorksIngestionApiRecommender).ExecuteAsync(ctx);
            return;
        }
        var anyRegion = ctx.GetEndpoint()?.Metadata.GetMetadata<AnyRegionMetadata>() is not null;
        if (RegionGuard.IsMisdirected(project.DataRegion, regions.Current, anyRegion))
        {
            await RegionResponses.Misdirected(project.DataRegion!, regions.Host(project.DataRegion!)).ExecuteAsync(ctx);
            return;
        }
        ProjectContext.Set(ctx, project);
        await next(ctx);
    }

    async ValueTask<(ProjectContext? Project, IResult? Error)> ResolveAsync(HttpContext ctx)
    {
        if (ApiKeyAuthenticator.HasKey(ctx.Request))
            return await apiKeys.AuthenticateAsync(ctx) is { } byKey
                ? (byKey, null)
                : (null, ApiResults.Unauthorized(AuthErrors.InvalidMissingApiKey));

        if (await sessions.GetCurrentAsync(ctx) is not { } me) return (null, ApiResults.Unauthorized(AuthErrors.NotSignedIn));
        if (!long.TryParse(ctx.Request.Headers[ProjectHeader].ToString(), out var projectId))
            return (null, ApiResults.BadRequest(AuthErrors.ProjectHeaderRequired(ProjectHeader)));
        return sessions.ResolveProject(me, projectId) is { } project
            ? (project, null)
            : (null, ApiResults.Forbidden(AuthErrors.NoProjectAccess));
    }
}

public static class ProjectAccessConventions
{
    public static RouteGroupBuilder RequireProjectAccess(this RouteGroupBuilder group) => group.WithMetadata(ProjectAccessMetadata.Instance);

    public static RouteHandlerBuilder AllowAnyRegion(this RouteHandlerBuilder route) => route.WithMetadata(AnyRegionMetadata.Instance);

    public static RouteHandlerBuilder RequireUser(this RouteHandlerBuilder route) =>
        route.WithMetadata(new EndpointAccessMetadata(EndpointAccess.AnyUser))
            .AddEndpointFilter((ic, next) => ProjectContext.Get(ic.HttpContext)?.UserId is not null
                ? next(ic)
                : ValueTask.FromResult<object?>(ApiResults.Forbidden(AuthErrors.ActionRequiresSignedUser)));

    public static RouteHandlerBuilder RequireEditor(this RouteHandlerBuilder route) =>
        route.WithMetadata(new EndpointAccessMetadata(EndpointAccess.Editor))
            .AddEndpointFilter((ic, next) => ProjectContext.Get(ic.HttpContext) is { UserId: not null, CanEdit: true }
                ? next(ic)
                : ValueTask.FromResult<object?>(ApiResults.Forbidden(AuthErrors.ActionRequiresEditorRole)));

    public static RouteHandlerBuilder AllowCatalogKeys(this RouteHandlerBuilder route) =>
        route.WithMetadata(CatalogEndpointMetadata.Instance)
            .WithMetadata(new EndpointAccessMetadata(EndpointAccess.CatalogRead));

    public static RouteHandlerBuilder RequireCatalogWriter(this RouteHandlerBuilder route) =>
        route.AllowCatalogKeys()
            .WithMetadata(new EndpointAccessMetadata(EndpointAccess.CatalogWrite))
            .AddEndpointFilter((ic, next) => ProjectContext.Get(ic.HttpContext) is { CanWriteCatalog: true }
                ? next(ic)
                : ValueTask.FromResult<object?>(ApiResults.Forbidden(AuthErrors.ActionRequiresOwnerAdminRoleCatalog)));

    public static RouteHandlerBuilder RequireOwner(this RouteHandlerBuilder route) =>
        route.WithMetadata(new EndpointAccessMetadata(EndpointAccess.Owner))
            .AddEndpointFilter((ic, next) => ProjectContext.Get(ic.HttpContext) is { UserId: not null, IsOwner: true }
                ? next(ic)
                : ValueTask.FromResult<object?>(ApiResults.Forbidden(AuthErrors.ActionRequiresOwnerRole)));

    public static RouteHandlerBuilder RequireManager(this RouteHandlerBuilder route) =>
        route.WithMetadata(new EndpointAccessMetadata(EndpointAccess.Manager))
            .AddEndpointFilter((ic, next) => ProjectContext.Get(ic.HttpContext) is { UserId: not null, CanManage: true }
                ? next(ic)
                : ValueTask.FromResult<object?>(ApiResults.Forbidden(AuthErrors.ActionRequiresOwnerAdminRole)));
}
