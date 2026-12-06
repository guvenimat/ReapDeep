using System.Globalization;
using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Ai;
using ReapDeep.QueryApi.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Insights;

public static class DashboardEndpoints
{
    const int MaxItems = 30;
    const int MaxDraftItems = 8;
    const int MaxDescriptionLength = 1000;
    const int MaxQueryLength = 32 * 1024;

    public static void MapDashboards(this RouteGroupBuilder api)
    {
        api.MapGet("/dashboards", List);
        api.MapGet("/dashboards/{id:long}", Get);
        api.MapPost("/dashboards", Create).RequireEditor();
        api.MapPost("/dashboards/from-draft", CreateFromDraft).RequireEditor();
        api.MapPut("/dashboards/{id:long}", Update).RequireEditor();
        api.MapDelete("/dashboards/{id:long}", Delete).RequireEditor();
    }

    static async Task<IResult> List(ProjectContext project, DashboardRepository dashboards, CancellationToken ct) =>
        ApiResults.Ok(new DashboardsResponse(await dashboards.ListAsync(project.ProjectId, ct)), AppJsonContext.Default.DashboardsResponse);

    static async Task<IResult> Get(long id, ProjectContext project, DashboardRepository dashboards, CancellationToken ct) =>
        await dashboards.GetAsync(project.ProjectId, id, ct) is { } detail
            ? ApiResults.Ok(detail, AppJsonContext.Default.DashboardDetail)
            : ApiResults.NotFound(InsightErrors.DashboardNotFound);

    static async Task<IResult> Create(DashboardBody req, ProjectContext project, DashboardRepository dashboards, CancellationToken ct)
    {
        var name = Ensure.NotBlank(req.Name, "name");
        var id = await dashboards.CreateAsync(project.ProjectId, name, Description(req.Description) ?? "", project.UserId!.Value, ct);
        if (req.InsightIds is { Count: > 0 } items && await SetItems(dashboards, project, id, items, ct) is { } error) return error;
        return ApiResults.Created((await dashboards.GetAsync(project.ProjectId, id, ct))!, AppJsonContext.Default.DashboardDetail);
    }

    static async Task<IResult> CreateFromDraft(DashboardFromDraftBody req, ProjectContext project, TrendService trends, FunnelService funnels,
        RetentionService retention, DashboardRepository dashboards, CancellationToken ct)
    {
        var name = Ensure.NotBlank(req.Name, "name");
        var description = Description(req.Description) ?? "";
        var items = req.Insights ?? [];
        Ensure.That(items.Count is >= 1 and <= MaxDraftItems, InsightErrors.DashboardInsightsCount);
        var (from, to) = DefaultRange(project);
        var rows = new List<(string Name, string Kind, string Query)>();
        foreach (var insight in items)
        {
            var insightName = Ensure.NotBlank(insight.Name, "name");
            var kind = Ensure.OneOf(insight.Kind, "kind", DashboardDraftRules.Kinds);
            Ensure.That(insight.Query.ValueKind == JsonValueKind.Object, InsightErrors.QueryMustJsonObject);
            var raw = insight.Query.GetRawText();
            Ensure.That(raw.Length <= MaxQueryLength, InsightErrors.QueryTooLarge);
            try
            {
                if (kind == "trends")
                    await trends.ValidateAsync(project, DashboardDraftRules.TrendRequestFromSaved(insight.Query, from, to), ct);
                else if (kind == "funnels")
                    await funnels.ValidateAsync(project, DashboardDraftRules.FunnelRequestFromSaved(insight.Query, from, to), ct);
                else
                    await retention.ValidateAsync(project, DashboardDraftRules.RetentionRequestFromSaved(insight.Query, from, to), ct);
            }
            catch (JsonException)
            {
                return ApiResults.BadRequest(InsightErrors.InvalidDashboardInsight(insightName, "query is not a valid request"));
            }
            catch (ValidationException e)
            {
                return ApiResults.BadRequest(InsightErrors.InvalidDashboardInsight(insightName, e.Error.Message));
            }
            catch (ApiException e)
            {
                return ApiResults.BadRequest(InsightErrors.InvalidDashboardInsight(insightName, e.Error.Message));
            }
            rows.Add((insightName, kind, raw));
        }
        var id = await dashboards.CreateWithInsightsAsync(project.ProjectId, name, description, project.UserId!.Value, rows, ct);
        return ApiResults.Created((await dashboards.GetAsync(project.ProjectId, id, ct))!, AppJsonContext.Default.DashboardDetail);
    }

    static (string From, string To) DefaultRange(ProjectContext project)
    {
        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, project.TimeZone).Date;
        return (today.AddDays(-29).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    static async Task<IResult> Update(long id, DashboardBody req, ProjectContext project, DashboardRepository dashboards, CancellationToken ct)
    {
        var name = req.Name is null ? null : Ensure.NotBlank(req.Name, "name");
        if (!await dashboards.UpdateAsync(project.ProjectId, id, name, Description(req.Description), ct)) return ApiResults.NotFound(InsightErrors.DashboardNotFound);
        if (req.InsightIds is { } items && await SetItems(dashboards, project, id, items, ct) is { } error) return error;
        return ApiResults.Ok((await dashboards.GetAsync(project.ProjectId, id, ct))!, AppJsonContext.Default.DashboardDetail);
    }

    static async Task<IResult> Delete(long id, ProjectContext project, DashboardRepository dashboards, CancellationToken ct) =>
        await dashboards.DeleteAsync(project.ProjectId, id, ct) ? Results.NoContent() : ApiResults.NotFound(InsightErrors.DashboardNotFound);

    static async Task<IResult?> SetItems(DashboardRepository dashboards, ProjectContext project, long id, List<long> items, CancellationToken ct)
    {
        var ids = items.Distinct().ToArray();
        Ensure.That(ids.Length <= MaxItems, InsightErrors.TooManyDashboardItems(MaxItems));
        return await dashboards.SetItemsAsync(project.ProjectId, id, ids, ct) switch
        {
            SetItemsResult.Updated => null,
            SetItemsResult.NotFound => ApiResults.NotFound(InsightErrors.DashboardNotFound),
            _ => ApiResults.BadRequest(InsightErrors.InsightIdsContainsUnknownInsight),
        };
    }

    static string? Description(string? description)
    {
        if (description is null) return null;
        var trimmed = description.Trim();
        Ensure.That(trimmed.Length <= MaxDescriptionLength, InsightErrors.DescriptionCharacters(MaxDescriptionLength));
        return trimmed;
    }
}
