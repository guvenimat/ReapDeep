using System.Security.Cryptography;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Ai;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.QueryApi.Replay;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.QueryApi.Organization;

public static class ProjectEndpoints
{
    const string PublicKeyPrefix = "pk_";
    const string RecommendationSecretPrefix = "rsk_";
    const string DefaultTimezone = "Europe/Istanbul";

    public static void MapProjects(this RouteGroupBuilder api)
    {
        api.MapGet("/project", Current).AllowAnyRegion();
        api.MapPatch("/project", UpdateSettings).RequireManager();
        api.MapGet("/project/autocapture", GetAutocapture);
        api.MapPut("/project/autocapture", SetAutocapture).RequireManager();
        api.MapGet("/project/replay", GetReplay);
        api.MapPut("/project/replay", SetReplay).RequireManager();
        api.MapPost("/projects", Create).RequireOwner().AllowAnyRegion();
        api.MapPut("/project/retention", SetDataRetention).RequireOwner();
        api.MapDelete("/project", Delete).RequireOwner().AllowAnyRegion();
        api.MapPost("/project/recommendation-secret", RotateRecommendationSecret).RequireManager();
    }

    static async Task<IResult> Current(ProjectContext project, ProjectRepository projects, AiProviders providers, AiAccessRepository access, RegionOptions regions,
        CancellationToken ct)
    {
        if (await projects.GetAsync(project.ProjectId, ct) is not { } detail) return ApiResults.NotFound(OrganizationErrors.ProjectNotFound);
        var state = await access.ForProjectAsync(project.ProjectId, ct);
        var effective = providers.ResolveEffective(state?.Provider, out _);
        var features = effective is not null ? state?.Effective ?? [] : [];
        return ApiResults.Ok((project.CanManage && project.UserId is not null ? detail : detail with { RecommendationSecret = null })
            with { IngestUrl = regions.Host(detail.DataRegion)?.IngestUrl, AiModel = effective?.Options.ModelLabel, AiFeatures = features },
            AppJsonContext.Default.ProjectDetail);
    }

    static async Task<IResult> UpdateSettings(ProjectSettingsRequest req, ProjectContext project, ProjectRepository projects, AiProviders providers,
        AiAccessRepository access, RegionOptions regions, CancellationToken ct)
    {
        Ensure.That(req.AnonymizeIp is not null || req.SensitiveDataScan is not null, OrganizationErrors.ProjectSettingsRequired);
        if (req.AnonymizeIp is { } anonymize) await projects.SetAnonymizeIpAsync(project.ProjectId, anonymize, ct);
        if (req.SensitiveDataScan is { } scan) await projects.SetSensitiveDataScanAsync(project.ProjectId, scan, ct);
        return await Current(project, projects, providers, access, regions, ct);
    }

    static async Task<IResult> GetAutocapture(ProjectContext project, ProjectRepository projects, CancellationToken ct)
    {
        var enabled = await projects.GetAutocaptureAsync(project.ProjectId, ct);
        return enabled is null
            ? ApiResults.NotFound(OrganizationErrors.ProjectNotFound)
            : ApiResults.Ok(new AutocaptureSettings(enabled.Value), AppJsonContext.Default.AutocaptureSettings);
    }

    static async Task<IResult> SetAutocapture(AutocaptureSettingsRequest req, ProjectContext project, ProjectRepository projects, CancellationToken ct)
    {
        Ensure.That(req.Enabled is not null, OrganizationErrors.AutocaptureEnabledRequired);
        await projects.SetAutocaptureEnabledAsync(project.ProjectId, req.Enabled!.Value, ct);
        return ApiResults.Ok(new AutocaptureSettings(req.Enabled.Value), AppJsonContext.Default.AutocaptureSettings);
    }

    static async Task<IResult> GetReplay(ProjectContext project, ProjectRepository projects, ReplayOptions options, CancellationToken ct)
    {
        var settings = await projects.GetReplayAsync(project.ProjectId, ct, options.RetentionDays);
        return settings is null
            ? ApiResults.NotFound(OrganizationErrors.ProjectNotFound)
            : ApiResults.Ok(settings, AppJsonContext.Default.ReplaySettings);
    }

    static async Task<IResult> SetReplay(ReplaySettingsRequest req, ProjectContext project, ProjectRepository projects, ReplayOptions options, CancellationToken ct)
    {
        Ensure.That(req.Enabled is not null, OrganizationErrors.ReplayEnabledRequired);
        Ensure.That(req.SampleRate is not null, OrganizationErrors.ReplaySampleRateRequired);
        Ensure.That(req.SampleRate is >= 0 and <= 100, OrganizationErrors.ReplaySampleRateOutOfRange);
        await projects.SetReplayAsync(project.ProjectId, req.Enabled!.Value, req.SampleRate!.Value, ct);
        return ApiResults.Ok(new ReplaySettings(req.Enabled.Value, req.SampleRate.Value, options.RetentionDays), AppJsonContext.Default.ReplaySettings);
    }

    static async Task<IResult> SetDataRetention(DataRetentionRequest req, ProjectContext project, ProjectRepository projects, AiProviders providers,
        AiAccessRepository access, RegionOptions regions, CancellationToken ct)
    {
        Ensure.That(req.RetentionDays is { } days && DataRetention.AllowedDays.Contains(days), OrganizationErrors.InvalidRetentionDays);
        return await projects.SetDataRetentionAsync(project.ProjectId, req.RetentionDays!.Value, req.Confirm, ct) switch
        {
            ProjectRepository.RetentionUpdate.NotFound => ApiResults.NotFound(OrganizationErrors.ProjectNotFound),
            ProjectRepository.RetentionUpdate.ConfirmationRequired => ApiResults.BadRequest(OrganizationErrors.RetentionConfirmationRequired),
            _ => await Current(project, projects, providers, access, regions, ct),
        };
    }

    static async Task<IResult> RotateRecommendationSecret(ProjectContext project, ProjectRepository projects, CancellationToken ct)
    {
        var secret = RecommendationSecretPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await projects.SetRecommendationSecretAsync(project.ProjectId, secret, ct);
        return ApiResults.Ok(new RecommendationSecretResponse(secret), AppJsonContext.Default.RecommendationSecretResponse);
    }

    static async Task<IResult> Delete(DeleteProjectRequest req, ProjectContext project, ProjectRepository projects, SessionService sessions,
        ApiKeyAuthenticator apiKeys, CancellationToken ct)
    {
        if (await projects.GetAsync(project.ProjectId, ct) is not { } current) return ApiResults.NotFound(OrganizationErrors.ProjectNotFound);
        Ensure.That(string.Equals(req.Confirm?.Trim(), current.Name, StringComparison.Ordinal), OrganizationErrors.ConfirmMustProjectName);
        return await projects.DeleteAsync(project.ProjectId, project.UserId!.Value, ct) switch
        {
            { LastProject: true } => ApiResults.Conflict(OrganizationErrors.LastProjectOrganizationCannotDeleted),
            { Deleted: { } deleted } => await Done(deleted),
            _ => ApiResults.NotFound(OrganizationErrors.ProjectNotFound),
        };

        async Task<IResult> Done(ProjectRepository.DeletedProject deleted)
        {
            foreach (var hash in deleted.KeyHashes) await apiKeys.InvalidateAsync(hash);
            foreach (var user in deleted.MemberIds) await sessions.InvalidateUserAsync(user);
            return Results.Accepted();
        }
    }

    static async Task<IResult> Create(CreateProjectRequest req, ProjectContext project, ProjectRepository projects, SessionService sessions,
        RegionOptions regions, CancellationToken ct)
    {
        var name = Ensure.NotBlank(req.Name, "name", 100);
        var timezone = req.Timezone?.Trim() is { Length: > 0 } tz ? tz : DefaultTimezone;
        Ensure.That(TimeZoneInfo.TryFindSystemTimeZoneById(timezone, out _), OrganizationErrors.UnknownTimezone(timezone));
        var dataRegion = req.DataRegion?.Trim() is { Length: > 0 } region ? region : regions.Current;
        Ensure.That(DataRegions.All.Contains(dataRegion, StringComparer.Ordinal), OrganizationErrors.InvalidDataRegion);
        var key = PublicKeyPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        if (await projects.CreateAsync(project.ProjectId, name, timezone, key, dataRegion, ct) is not { } created)
            return ApiResults.Conflict(OrganizationErrors.ProjectNameTaken(name));
        foreach (var memberId in await projects.MemberIdsAsync(created.OrganizationId, ct)) await sessions.InvalidateUserAsync(memberId);
        return ApiResults.Created(created with { IngestUrl = regions.Host(created.DataRegion)?.IngestUrl }, AppJsonContext.Default.ProjectDetail);
    }
}
