using ReapDeep.Analytics;
using ReapDeep.Analytics.Experiments;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Currency;
using ReapDeep.QueryApi.Flags;
using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.QueryApi.Notifications;

namespace ReapDeep.QueryApi.Experiments;

public static class ExperimentEndpoints
{
    public static void MapExperiments(this RouteGroupBuilder api)
    {
        api.MapGet("/experiments", List);
        api.MapGet("/experiments/{id:long}", Get);
        api.MapGet("/experiments/{id:long}/results", GetResults);
        api.MapPost("/experiments/sample-size", SampleSize).RequireUser();
        api.MapPost("/experiments", Create).RequireManager();
        api.MapPut("/experiments/{id:long}", Update).RequireManager();
        api.MapPost("/experiments/{id:long}/start", Start).RequireManager();
        api.MapPost("/experiments/{id:long}/stop", Stop).RequireManager();
        api.MapDelete("/experiments/{id:long}", Delete).RequireManager();
    }

    static IResult SampleSize(SampleSizeRequest req) =>
        ApiResults.Ok(ExperimentStats.ForTwoProportions(req.BaselineRate ?? 0.1, req.RelativeLift ?? 0.2, req.Alpha ?? ExperimentStats.Alpha,
            req.Power ?? 0.8, req.Variants ?? 2), AppJsonContext.Default.SampleSize);

    static async Task<IResult> List(ProjectContext project, ExperimentRepository experiments, CancellationToken ct) =>
        ApiResults.Ok(new ExperimentsResponse(await experiments.ListAsync(project.ProjectId, ct)), AppJsonContext.Default.ExperimentsResponse);

    static async Task<IResult> Get(long id, ProjectContext project, ExperimentRepository experiments, CancellationToken ct) =>
        await experiments.GetAsync(project.ProjectId, id, ct) is { } x
            ? ApiResults.Ok(x, AppJsonContext.Default.Experiment)
            : ApiResults.NotFound(ExperimentErrors.ExperimentNotFound);

    static async Task<IResult> GetResults(long id, ProjectContext project, ExperimentRepository experiments, ExperimentService service,
        CurrencyRepository currencies, AnalyticsCache cache, HttpContext http, CancellationToken ct)
    {
        if (await experiments.GetAsync(project.ProjectId, id, ct) is not { } x) return ApiResults.NotFound(ExperimentErrors.ExperimentNotFound);
        var currency = await currencies.GetAsync(project.ProjectId, ct);
        var key = ExperimentService.Key(x, DateTime.UtcNow, CurrencyRules.CacheKey(currency));
        return ApiResults.Ok(await cache.GetOrRunAsync(http, project, "experiments", key, AppJsonContext.Default.ExperimentResultsKey, null, null,
            AppJsonContext.Default.ExperimentResults, () => service.RunAsync(project, x, currency, ct), (r, ms) => r with { TookMs = ms }, ct),
            AppJsonContext.Default.ExperimentResults);
    }

    static async Task<IResult> Create(ExperimentBody req, ProjectContext project, ExperimentRepository experiments, FlagRepository flags, CancellationToken ct)
    {
        Ensure.That(req.FlagId is not null, ExperimentErrors.FlagIdRequired);
        var values = await ValuesAsync(req, null, project, flags, ct);
        if (values is null) return ApiResults.BadRequest(ExperimentErrors.FlagNotInProject(req.FlagId));
        Ensure.That(await experiments.CountAsync(project.ProjectId, ct) < ExperimentRules.MaxExperimentsPerProject,
            ExperimentErrors.TooManyExperiments(ExperimentRules.MaxExperimentsPerProject));
        return await experiments.CreateAsync(project.ProjectId, values, project.UserId!.Value, ct) is { } created
            ? ApiResults.Created(created, AppJsonContext.Default.Experiment)
            : ApiResults.NotFound(ExperimentErrors.ExperimentNotFound);
    }

    static async Task<IResult> Update(long id, ExperimentBody req, ProjectContext project, ExperimentRepository experiments, FlagRepository flags, CancellationToken ct)
    {
        if (await experiments.GetAsync(project.ProjectId, id, ct) is not { } current) return ApiResults.NotFound(ExperimentErrors.ExperimentNotFound);
        if (req.FlagId is { } flagId && flagId != current.FlagId && current.Status != ExperimentStatus.Draft)
            return ApiResults.Conflict(ExperimentErrors.FlagExperimentChangedWhileDraft);
        var values = await ValuesAsync(req, current, project, flags, ct);
        if (values is null) return ApiResults.BadRequest(ExperimentErrors.FlagNotInProject(req.FlagId));
        return await experiments.UpdateAsync(project.ProjectId, id, values, project.UserId!.Value, ct) is { } updated
            ? ApiResults.Ok(updated, AppJsonContext.Default.Experiment)
            : ApiResults.Conflict(ExperimentErrors.ExperimentChangedWhileSavingReloadTry);
    }

    static async Task<IResult> Start(long id, ProjectContext project, ExperimentRepository experiments, CancellationToken ct)
    {
        if (await experiments.GetAsync(project.ProjectId, id, ct) is not { } current) return ApiResults.NotFound(ExperimentErrors.ExperimentNotFound);
        if (current.Status != ExperimentStatus.Draft) return ApiResults.Conflict(ExperimentErrors.DraftExperimentStarted(current.Status));
        ExperimentRules.Control(current.ControlVariant, current.Variants);
        return await experiments.StartAsync(project.ProjectId, id, project.UserId!.Value, ct) is { } started
            ? ApiResults.Ok(started, AppJsonContext.Default.Experiment)
            : ApiResults.Conflict(ExperimentErrors.ExperimentCouldStartedEndDatePassed);
    }

    static async Task<IResult> Stop(long id, ProjectContext project, ExperimentRepository experiments, NotificationRepository notifications,
        CancellationToken ct)
    {
        if (await experiments.GetAsync(project.ProjectId, id, ct) is not { } current) return ApiResults.NotFound(ExperimentErrors.ExperimentNotFound);
        if (current.Status != ExperimentStatus.Running) return ApiResults.Conflict(ExperimentErrors.RunningExperimentStopped(current.Status));
        if (await experiments.StopAsync(project.ProjectId, id, project.UserId!.Value, ct) is not { } stopped)
            return ApiResults.Conflict(ExperimentErrors.ExperimentLongerRunning);
        await notifications.AddAsync(project.ProjectId, NotificationKinds.ExperimentResult, $"Experiment \"{stopped.Name}\" stopped",
            "The results are ready: open the experiment to compare the variants.", $"#/experiments/{id}", ct);
        return ApiResults.Ok(stopped, AppJsonContext.Default.Experiment);
    }

    static async Task<IResult> Delete(long id, ProjectContext project, ExperimentRepository experiments, CancellationToken ct)
    {
        if (await experiments.GetAsync(project.ProjectId, id, ct) is not { } current) return ApiResults.NotFound(ExperimentErrors.ExperimentNotFound);
        if (current.Status == ExperimentStatus.Running) return ApiResults.Conflict(ExperimentErrors.StopExperimentBeforeDeleting);
        return await experiments.DeleteAsync(project.ProjectId, id, ct) ? Results.NoContent() : ApiResults.Conflict(ExperimentErrors.StopExperimentBeforeDeleting);
    }

    static async Task<ExperimentRepository.ExperimentValues?> ValuesAsync(ExperimentBody req, Experiment? current, ProjectContext project, FlagRepository flags,
        CancellationToken ct)
    {
        var flagId = req.FlagId ?? current!.FlagId;
        if (await flags.GetAsync(project.ProjectId, flagId, ct) is not { } flag) return null;

        var name = Ensure.NotBlank(req.Name ?? current?.Name, "name", ExperimentRules.MaxNameLength);
        var description = (req.Description ?? current?.Description ?? "").Trim();
        Ensure.That(description.Length <= ExperimentRules.MaxDescriptionLength, ExperimentErrors.DescriptionCharacters(ExperimentRules.MaxDescriptionLength));
        var sameFlag = current is not null && flagId == current.FlagId;
        var control = ExperimentRules.Control(req.ControlVariant ?? (sameFlag ? current!.ControlVariant : null), flag.Variants);
        var metric = ExperimentRules.Metric(req.Metric ?? current?.Metric);
        var secondary = ExperimentRules.SecondaryMetrics(req.SecondaryMetrics ?? current?.SecondaryMetrics);
        var analysis = ExperimentRules.Analysis(req.Analysis ?? current?.Analysis);
        var start = Date(req.StartDate, current?.StartDate, project.TimeZone, isEnd: false, "start_date");
        var end = Date(req.EndDate, current?.EndDate, project.TimeZone, isEnd: true, "end_date");
        Ensure.That(start is not null || current is null || current.Status == ExperimentStatus.Draft, ExperimentErrors.StartDateCannotRemovedOnceExperiment);
        Ensure.That(start is null || end is null || end > start, ExperimentErrors.EndDateMustAfterStartDate);
        if (start is not null && end is not null)
            Ensure.That(end.Value - start.Value <= TimeSpan.FromDays(ExperimentRules.MaxRangeDays), ExperimentErrors.ExperimentRunDays(ExperimentRules.MaxRangeDays));
        return new ExperimentRepository.ExperimentValues(name, description, flagId, control, ExperimentRules.MetricJson(metric),
            ExperimentRules.MetricsJson(secondary), ExperimentRules.AnalysisJson(analysis), start, end);
    }

    static DateTime? Date(string? requested, DateTime? current, TimeZoneInfo tz, bool isEnd, string name) => requested switch
    {
        null => current,
        "" => null,
        _ => TimeRange.ParseBoundary(requested.Trim(), tz, isEnd, name),
    };
}
