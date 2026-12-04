using System.Security.Cryptography;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Experiments;
using ReapDeep.Analytics.Flags;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Experiments;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Flags;

public static class FlagEndpoints
{
    const int MaxNameLength = 200;
    const int MaxDescriptionLength = 1000;

    public static void MapFlags(this RouteGroupBuilder api)
    {
        api.MapGet("/flags", List);
        api.MapGet("/flags/{id:long}", Get);
        api.MapPost("/flags", Create).RequireManager();
        api.MapPut("/flags/{id:long}", Update).RequireManager();
        api.MapDelete("/flags/{id:long}", Delete).RequireManager();
    }

    static async Task<IResult> List(ProjectContext project, FlagRepository flags, CancellationToken ct) =>
        ApiResults.Ok(new FeatureFlagsResponse(await flags.ListAsync(project.ProjectId, ct)), AppJsonContext.Default.FeatureFlagsResponse);

    static async Task<IResult> Get(long id, ProjectContext project, FlagRepository flags, CancellationToken ct) =>
        await flags.GetAsync(project.ProjectId, id, ct) is { } flag
            ? ApiResults.Ok(flag, AppJsonContext.Default.FeatureFlag)
            : ApiResults.NotFound(FlagErrors.FlagNotFound);

    static async Task<IResult> Create(FlagBody req, ProjectContext project, FlagRepository flags, CancellationToken ct)
    {
        var key = FlagRules.Key(req.Key);
        var values = Values(req, key, null);
        await EnsureCohortsAsync(project, values, flags, ct);
        Ensure.That(await flags.CountAsync(project.ProjectId, ct) < FlagRules.MaxFlagsPerProject,
            FlagErrors.TooManyFlags(FlagRules.MaxFlagsPerProject));
        var salt = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var cohortIds = FlagRules.CohortIds(FlagRules.ParseConditions(values.Conditions)).ToArray();
        return await flags.CreateAsync(project.ProjectId, key, values, salt, project.UserId!.Value, cohortIds, ct) is { } created
            ? ApiResults.Created(created, AppJsonContext.Default.FeatureFlag)
            : ApiResults.Conflict(FlagErrors.KeyTaken(key));
    }

    static async Task<IResult> Update(long id, FlagBody req, ProjectContext project, FlagRepository flags, ExperimentRepository experiments, CancellationToken ct)
    {
        if (await flags.GetAsync(project.ProjectId, id, ct) is not { } current) return ApiResults.NotFound(FlagErrors.FlagNotFound);
        Ensure.That(req.Key is null || req.Key.Trim() == current.Key, FlagErrors.KeyCannotChangedCreateNewFlag);
        var values = Values(req, current.Key, current);
        await EnsureCohortsAsync(project, values, flags, ct);
        var variantsChanged = !ExperimentRules.SameVariants(FlagRules.ParseVariants(values.Variants), current.Variants);
        if (variantsChanged && await experiments.NamesForFlagAsync(project.ProjectId, id, runningOnly: true, ct) is [var running, ..])
            return VariantsLocked(current.Key, running);
        var cohortIds = FlagRules.CohortIds(FlagRules.ParseConditions(values.Conditions)).ToArray();
        if (await flags.UpdateAsync(project.ProjectId, id, values, project.UserId!.Value, cohortIds, ct) is { } updated)
            return ApiResults.Ok(updated, AppJsonContext.Default.FeatureFlag);
        return await experiments.NamesForFlagAsync(project.ProjectId, id, runningOnly: true, ct) is [var started, ..]
            ? VariantsLocked(current.Key, started)
            : ApiResults.NotFound(FlagErrors.FlagNotFound);
    }

    static IResult VariantsLocked(string key, string experiment) =>
        ApiResults.Conflict(FlagErrors.VariantsLockedWhileExperimentRunningStop(key, experiment));

    static async Task<IResult> Delete(long id, ProjectContext project, FlagRepository flags, ExperimentRepository experiments, CancellationToken ct)
    {
        if (await experiments.NamesForFlagAsync(project.ProjectId, id, runningOnly: false, ct) is { Count: > 0 } names)
            return ApiResults.Conflict(FlagErrors.DeleteBlockedByExperiments(names));
        return await flags.DeleteAsync(project.ProjectId, id, ct) ? Results.NoContent() : ApiResults.NotFound(FlagErrors.FlagNotFound);
    }

    static async Task EnsureCohortsAsync(ProjectContext project, FlagRepository.FlagValues values, FlagRepository flags, CancellationToken ct)
    {
        var ids = FlagRules.CohortIds(FlagRules.ParseConditions(values.Conditions)).ToArray();
        if (ids.Length == 0) return;
        var found = await flags.ExistingCohortsAsync(project.ProjectId, ids, ct);
        var missing = ids.Except(found).ToList();
        Ensure.That(missing.Count == 0, FlagErrors.UnknownCohorts(string.Join(", ", missing)));
    }

    static FlagRepository.FlagValues Values(FlagBody req, string key, FeatureFlag? current)
    {
        var name = (req.Name ?? current?.Name)?.Trim() is { Length: > 0 } n ? n : key;
        Ensure.That(name.Length <= MaxNameLength, FlagErrors.NameCharacters(MaxNameLength));
        var description = (req.Description ?? current?.Description ?? "").Trim();
        Ensure.That(description.Length <= MaxDescriptionLength, FlagErrors.DescriptionCharacters(MaxDescriptionLength));
        var rollout = FlagRules.Rollout(req.RolloutPercentage ?? current?.RolloutPercentage);
        var variants = FlagRules.Variants(req.Variants ?? current?.Variants);
        var conditions = FlagRules.Conditions(req.Conditions ?? current?.Conditions);
        var enabled = req.Enabled ?? current?.Enabled ?? false;
        return new FlagRepository.FlagValues(name, description, enabled, rollout, FlagRules.VariantsJson(variants), FlagRules.ConditionsJson(conditions));
    }
}
