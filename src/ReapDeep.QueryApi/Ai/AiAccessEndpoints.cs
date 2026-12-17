using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Ai;

public sealed class PlatformAdmins(PlatformOptions options)
{
    public const string Admin = "admin";
    public const string Viewer = "viewer";

    readonly HashSet<string> _admins = Emails(options.AdminEmails);
    readonly HashSet<string> _viewers = Emails(options.ViewerEmails);

    static HashSet<string> Emails(string? list) => (list ?? "")
        .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(SessionService.NormalizeEmail).ToHashSet(StringComparer.Ordinal);

    public bool IsAdmin(string? email) => email is not null && _admins.Contains(SessionService.NormalizeEmail(email));

    public string? RoleOf(string? email) =>
        email is null ? null
        : _admins.Contains(SessionService.NormalizeEmail(email)) ? Admin
        : _viewers.Contains(SessionService.NormalizeEmail(email)) ? Viewer
        : null;
}

public sealed record PlatformAuditEntry(long Id, string ActorEmail, long? OrganizationId, string OrganizationName, string Action, JsonElement Before,
    JsonElement After, DateTime CreatedAt);
public sealed record PlatformAuditResponse(List<PlatformAuditEntry> Entries);

public static class AiAccessEndpoints
{
    public static void MapAiAccess(this RouteGroupBuilder api)
    {
        api.MapGet("/organization/ai", Get).RequireUser();
        api.MapPut("/organization/ai", SetCustomer).RequireManager();
        api.MapGet("/organization/ai/usage", Usage).RequireUser();
    }

    public static void MapPlatform(this WebApplication app)
    {
        var platform = app.MapGroup("/api/v1/platform").AddEndpointFilter(async (ic, next) =>
        {
            var ctx = ic.HttpContext;
            if (await ctx.RequestServices.GetRequiredService<SessionService>().GetCurrentAsync(ctx) is not { } me)
                return ApiResults.Unauthorized(AiErrors.NotSignedIn);
            var role = ctx.RequestServices.GetRequiredService<PlatformAdmins>().RoleOf(me.User.Email);
            if (role is null) return ApiResults.Forbidden(AiErrors.PlatformOnly);
            if (role != PlatformAdmins.Admin && !HttpMethods.IsGet(ctx.Request.Method))
                return ApiResults.Forbidden(AiErrors.PlatformReadOnly);
            ctx.Items[ActorKey] = me.User.Email;
            return await next(ic);
        });
        platform.MapGet("/organizations", ListOrganizations);
        platform.MapPut("/organizations/{id:long}/ai", SetPlatform);
        platform.MapGet("/audit", Audit);
    }

    static async Task<IResult> Get(ProjectContext project, AiAccessRepository access, AiProviders providers, CancellationToken ct) =>
        await access.ForProjectAsync(project.ProjectId, ct) is { } state
            ? ApiResults.Ok(Response(state, providers), AppJsonContext.Default.AiAccessResponse)
            : ApiResults.NotFound(AiErrors.ProjectNotFound);

    static async Task<IResult> SetCustomer(AiAccessBody req, ProjectContext project, AiAccessRepository access, AiProviders providers, CancellationToken ct)
    {
        if (await access.ForProjectAsync(project.ProjectId, ct) is not { } state) return ApiResults.NotFound(AiErrors.ProjectNotFound);
        var hasProvider = req.TryGetProvider(out var provider);
        if (hasProvider && provider is not null) Ensure.That(providers.IsAvailable(provider), AiErrors.UnknownProvider(provider));
        var features = req.Features is null ? state.CustomerFeatures : AiFeatures.Validate(req.Features);
        await access.SetCustomerAsync(state.OrganizationId, req.Enabled ?? state.CustomerEnabled, [.. features], hasProvider, provider, ct);
        return await Get(project, access, providers, ct);
    }

    static async Task<IResult> Usage(int? days, HttpContext ctx, ProjectContext project, AiAccessRepository access, AiUsageRepository usage,
        SessionService sessions, CancellationToken ct)
    {
        var window = Ensure.InRange(days ?? 30, 1, 90, "days");
        var state = await access.ForProjectAsync(project.ProjectId, ct);
        if (state is null) return ApiResults.NotFound(AiErrors.ProjectNotFound);
        var me = await sessions.GetCurrentAsync(ctx);
        var projectIds = me?.Projects.Where(p => p.OrganizationId == state.OrganizationId).Select(p => p.Id).ToList() ?? [];
        return ApiResults.Ok(await usage.QueryAsync(state.OrganizationId, projectIds, window, ct), AppJsonContext.Default.AiUsageResponse);
    }

    static async Task<IResult> ListOrganizations(AiAccessRepository access, AiProviders providers, CancellationToken ct)
    {
        var rows = await access.ListAsync(ct);
        var model = providers.ResolveEffective(null, out _)?.Options.ModelLabel;
        return ApiResults.Ok(new PlatformOrganizationsResponse([.. rows.Select(r =>
        {
            var s = r.ToState();
            var effective = providers.ResolveEffective(s.Provider, out _);
            return new PlatformOrganization(r.OrganizationId, r.OrganizationName, r.Projects, r.Members, s.PlatformEnabled,
                [.. AiFeatures.All.Where(s.PlatformFeatures.Contains)], s.CustomerEnabled, s.CustomerFeatures, s.Effective, effective?.Name);
        })], model), AppJsonContext.Default.PlatformOrganizationsResponse);
    }

    const string ActorKey = "platform-actor";

    static async Task<IResult> SetPlatform(long id, AiAccessBody req, HttpContext ctx, AiAccessRepository access, AiProviders providers, CancellationToken ct)
    {
        var rows = await access.ListAsync(ct);
        if (rows.FirstOrDefault(r => r.OrganizationId == id)?.ToState() is not { } current) return ApiResults.NotFound(AiErrors.OrganizationNotFound);
        var hasProvider = req.TryGetProvider(out var provider);
        if (hasProvider && provider is not null) Ensure.That(providers.IsAvailable(provider), AiErrors.UnknownProvider(provider));
        var features = req.Features is null ? current.PlatformFeatures : AiFeatures.Validate(req.Features);
        var enabled = req.Enabled ?? current.PlatformEnabled;
        var nextProvider = hasProvider ? provider : current.Provider;
        await access.SetPlatformAsync(id, enabled, [.. features], hasProvider, provider, ct);
        if (enabled != current.PlatformEnabled || !features.SequenceEqual(AiFeatures.All.Where(current.PlatformFeatures.Contains))
            || nextProvider != current.Provider)
            await access.AuditAsync((string)ctx.Items[ActorKey]!, id, current.OrganizationName, "ai_access",
                State(current.PlatformEnabled, [.. AiFeatures.All.Where(current.PlatformFeatures.Contains)], current.Provider),
                State(enabled, features, nextProvider), ct);
        return await ListOrganizations(access, providers, ct);
    }

    static string State(bool enabled, List<string> features, string? provider) =>
        new System.Text.Json.Nodes.JsonObject
        {
            ["enabled"] = enabled,
            ["features"] = new System.Text.Json.Nodes.JsonArray(features.Select(f => (System.Text.Json.Nodes.JsonNode?)f).ToArray()),
            ["provider"] = provider,
        }.ToJsonString();

    static async Task<IResult> Audit(AiAccessRepository access, int? limit, CancellationToken ct) =>
        ApiResults.Ok(new PlatformAuditResponse(await access.AuditLogAsync(Math.Clamp(limit ?? 50, 1, 200), ct)), AppJsonContext.Default.PlatformAuditResponse);

    public static AiAccessResponse Response(AiAccessState s, AiProviders providers)
    {
        var effective = providers.ResolveEffective(s.Provider, out _);
        return new(s.PlatformEnabled, s.Allowed, s.CustomerEnabled, [.. AiFeatures.All.Where(s.CustomerFeatures.Contains)], s.Effective,
            effective?.Options.ModelLabel, effective?.Name, s.Provider, [.. providers.AvailableInfos]);
    }
}
