using System.Text;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Sso;

public static class SsoEndpoints
{
    public static void MapSso(this RouteGroupBuilder api)
    {
        api.MapGet("/sso", Get).RequireOwner();
        api.MapPut("/sso/oidc", PutOidc).RequireOwner();
        api.MapDelete("/sso/oidc", DeleteOidc).RequireOwner();
        api.MapPut("/sso/saml", PutSaml).RequireOwner();
        api.MapDelete("/sso/saml", DeleteSaml).RequireOwner();
        api.MapPut("/sso/domains", PutDomains).RequireOwner();
        api.MapPut("/sso/enforcement", PutEnforcement).RequireOwner();
    }

    public static void MapSsoAuth(this RouteGroupBuilder group)
    {
        group.MapPost("/sso/start", Start).RequireRateLimiting(AuthEndpoints.AccountRateLimit);
        group.MapGet("/sso/oidc/callback", Callback).RequireRateLimiting(AuthEndpoints.AccountRateLimit);
        group.MapGet("/sso/saml/metadata", Metadata);
        group.MapPost("/sso/saml/acs", Acs).RequireRateLimiting(AuthEndpoints.AccountRateLimit);
        group.MapGet("/sso/saml/complete", Complete).RequireRateLimiting(AuthEndpoints.AccountRateLimit);
    }

    static async Task<IResult> Get(ProjectContext project, SsoService sso, CancellationToken ct) =>
        !sso.Configured
            ? ApiResults.Error(StatusCodes.Status503ServiceUnavailable, SsoErrors.NotConfigured)
            : ApiResults.Ok(await sso.GetAsync(project.ProjectId, ct), AppJsonContext.Default.SsoResponse);

    static async Task<IResult> PutOidc(SsoOidcBody body, ProjectContext project, SsoService sso, CancellationToken ct) =>
        !sso.Configured
            ? ApiResults.Error(StatusCodes.Status503ServiceUnavailable, SsoErrors.NotConfigured)
            : ApiResults.Ok(await sso.SaveOidcAsync(project.ProjectId, body, ct), AppJsonContext.Default.SsoResponse);

    static async Task<IResult> PutSaml(SsoSamlBody body, ProjectContext project, SsoService sso, CancellationToken ct) =>
        !sso.Configured
            ? ApiResults.Error(StatusCodes.Status503ServiceUnavailable, SsoErrors.NotConfigured)
            : ApiResults.Ok(await sso.SaveSamlAsync(project.ProjectId, body, ct), AppJsonContext.Default.SsoResponse);

    static async Task<IResult> DeleteOidc(ProjectContext project, SsoService sso, CancellationToken ct) =>
        !sso.Configured
            ? ApiResults.Error(StatusCodes.Status503ServiceUnavailable, SsoErrors.NotConfigured)
            : await DeleteAsync(project, sso, ct);

    static async Task<IResult> DeleteSaml(ProjectContext project, SsoService sso, CancellationToken ct) =>
        !sso.Configured
            ? ApiResults.Error(StatusCodes.Status503ServiceUnavailable, SsoErrors.NotConfigured)
            : await DeleteSamlAsync(project, sso, ct);

    static async Task<IResult> DeleteAsync(ProjectContext project, SsoService sso, CancellationToken ct)
    {
        await sso.DeleteOidcAsync(project.ProjectId, ct);
        return Results.NoContent();
    }

    static async Task<IResult> DeleteSamlAsync(ProjectContext project, SsoService sso, CancellationToken ct)
    {
        await sso.DeleteSamlAsync(project.ProjectId, ct);
        return Results.NoContent();
    }

    static async Task<IResult> PutDomains(SsoDomainsBody body, ProjectContext project, SsoService sso, CancellationToken ct)
    {
        if (!sso.Configured) return ApiResults.Error(StatusCodes.Status503ServiceUnavailable, SsoErrors.NotConfigured);
        var (state, taken) = await sso.ReplaceDomainsAsync(project.ProjectId, body, ct);
        return taken is null
            ? ApiResults.Ok(state!, AppJsonContext.Default.SsoResponse)
            : ApiResults.Conflict(SsoErrors.DomainTaken);
    }

    static async Task<IResult> PutEnforcement(SsoEnforcementBody body, ProjectContext project, SsoService sso, SessionService sessions,
        CancellationToken ct)
    {
        if (!sso.Configured) return ApiResults.Error(StatusCodes.Status503ServiceUnavailable, SsoErrors.NotConfigured);
        Ensure.That(body.Enforced is not null, SsoErrors.EnforcedRequired);
        var (state, userIds) = await sso.SetEnforcementAsync(project.ProjectId, body.Enforced!.Value, ct);
        foreach (var userId in userIds) await sessions.InvalidateUserAsync(userId);
        return ApiResults.Ok(state, AppJsonContext.Default.SsoResponse);
    }

    static async Task<IResult> Start(SsoStartRequest body, HttpContext ctx, SsoService sso, SsoSignInService signIn, CancellationToken ct)
    {
        if (!sso.Configured) return ApiResults.Error(StatusCodes.Status503ServiceUnavailable, SsoErrors.NotConfigured);
        var result = await signIn.StartAsync(body, ctx, ct);
        return result.Outcome switch
        {
            SsoStartOutcome.Started => ApiResults.Ok(result.Response!, AppJsonContext.Default.SsoStartResponse),
            SsoStartOutcome.DomainNotConfigured => ApiResults.NotFound(SsoErrors.NotConfiguredForDomain),
            SsoStartOutcome.DiscoveryFailed => ApiResults.BadRequest(SsoErrors.DiscoveryFailed),
            _ => ApiResults.Error(StatusCodes.Status503ServiceUnavailable, SsoErrors.Unavailable),
        };
    }

    static Task<IResult> Callback(HttpContext ctx, SsoSignInService signIn, CancellationToken ct) => signIn.CallbackAsync(ctx, ct);

    static IResult Metadata(SsoService sso) =>
        Results.Content(SamlMetadata.Build(sso.SamlSpEntityId, sso.SamlAcsUrl), "application/samlmetadata+xml", Encoding.UTF8);

    static Task<IResult> Acs(HttpContext ctx, SsoSignInService signIn, CancellationToken ct) => signIn.AcsAsync(ctx, ct);

    static Task<IResult> Complete(HttpContext ctx, SsoSignInService signIn, CancellationToken ct) => signIn.CompleteAsync(ctx, ct);
}
