using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Alerts;
using ReapDeep.QueryApi.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Catalog;
using ReapDeep.QueryApi.Experiments;
using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.QueryApi.Metadata;

namespace ReapDeep.QueryApi.Ai;

public sealed class DigestService(WebAnalyticsService web, RfmService rfm, CatalogService catalog, ExperimentRepository experiments, MetadataRepository metadata,
    AiGateway ai, DigestRepository notes, EmailSender email, AuthOptions auth, ILogger<DigestService> log)
{
    public async Task<(AiAnswer Answer, long NoteId)> WriteAsync(ProjectContext project, DigestPeriod period, string trigger, CancellationToken ct)
    {
        async Task<JsonNode?> Part<T>(string name, Func<Task<T>> run, Func<T, JsonNode?> map)
        {
            try
            {
                return map(await run());
            }
            catch (Exception ex) when (ex is ValidationException or InvalidOperationException or MySqlConnector.MySqlException)
            {
                log.LogInformation("Digest part {Part} skipped: {Error}", name, ex.Message);
                return null;
            }
        }

        var days = (period.To ?? DateOnly.FromDateTime(DateTime.UtcNow)).DayNumber - period.From.DayNumber + 1;
        var meta = await metadata.GetAsync(project.ProjectId, ct);
        var data = new JsonObject
        {
            ["period"] = $"{period.Label}: {period.FromText} to {period.ToText ?? "now"} ({project.TimeZoneId})",
            ["web"] = await Part("web", () => web.RunAsync(project, new WebAnalyticsRequest(period.FromText, period.ToText, "day", null, 5, false), ct),
                r => JsonSerializer.SerializeToNode(r with { TookMs = 0, Series = [] }, AppJsonContext.Default.WebAnalyticsResponse)),
            ["rfm_segments"] = await Part("rfm", () => rfm.RunAsync(project, new RfmRequest(90, null, null, null, false), ct),
                r => new JsonArray(r.Segments.Where(s => s.Persons > 0).Select(s => (JsonNode?)new JsonObject
                {
                    ["segment"] = s.Name, ["persons"] = s.Persons, ["share"] = Math.Round(s.Share, 3), ["revenue_share"] = Math.Round(s.RevenueShare, 3),
                }).ToArray())),
            ["recommendations_last_days"] = days <= 7 ? 7 : 30,
            ["recommendations"] = await Part("recommendations", () => catalog.PerformanceAsync(project, days <= 7 ? 7 : 30, ct),
                r => JsonSerializer.SerializeToNode(r.Rows, AppJsonContext.Default.ListRecommendationPerformance)),
            ["experiments"] = new JsonArray((await experiments.ListAsync(project.ProjectId, ct)).Take(20).Select(x => (JsonNode?)new JsonObject
            {
                ["name"] = x.Name, ["status"] = x.Status, ["flag"] = x.FlagKey, ["goal"] = x.Metric.Event ?? x.Metric.Kind,
            }).ToArray()),
            ["events"] = new JsonArray(meta.Events.OrderByDescending(e => e.LastSeenAt).Take(80).Select(e => (JsonNode?)e.Name).ToArray()),
        };
        var reply = await ai.AskAsync(project, AiFeatures.Digest, AiTasks.Digest, $$"""
            Task: write a strategy note for the store team covering {{period.Label}}, from these numbers: traffic and its sources, devices,
            top pages, customer segments (RFM), how recommendations perform, and the experiments that exist. Findings name the biggest
            changes and risks; the recommendation is the single most valuable thing to do next. Also propose up to 3 A/B experiments that
            are not already running: each must be a change on the website that a feature flag can switch between a control and a test
            version (a page, a component, a message, an offer shown on the site); campaigns sent outside the site, such as emails, are not
            experiments here.
            JSON schema of your reply: {"summary": string, "findings": [string, at most 5], "recommendation": string, "caveats": [string, at most 3],
            "next_steps": [string, at most 3], "experiments": [{"name": string, "hypothesis": string, "goal_event": one name from data.events,
            "flag_key": short lowercase key with letters, digits and "-"}]}.
            """, data, null, ct);
        var answer = AiParse.Answer(reply, withExperiments: true);
        var known = meta.Events.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        answer = answer with { Experiments = answer.Experiments?.Where(i => known.Contains(i.GoalEvent)).ToList() };
        var id = await notes.SaveNoteAsync(project.ProjectId, trigger, period.FromText, period.ToText ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, project.TimeZone)).ToString("yyyy-MM-dd"),
            answer, ct);
        return (answer, id);
    }

    public async Task<string?> EmailAsync(string projectName, DigestPeriod period, AiAnswer answer, string[] to, long noteId, CancellationToken ct)
    {
        if (to.Length == 0) return null;
        if (!email.Configured) return "No SMTP server is configured; the note was saved without e-mail";
        var link = $"{auth.PublicBaseUrl}/#/ai";
        var text = new StringBuilder()
            .AppendLine(answer.Summary).AppendLine();
        if (answer.Findings.Count > 0) { text.AppendLine("Findings:"); foreach (var f in answer.Findings) text.AppendLine("- " + f); text.AppendLine(); }
        if (answer.Recommendation is { } r) text.AppendLine("Recommendation: " + r).AppendLine();
        if (answer.Experiments is { Count: > 0 } ideas) { text.AppendLine("Experiment ideas:"); foreach (var i in ideas) text.AppendLine($"- {i.Name}: {i.Hypothesis} (goal: {i.GoalEvent})"); text.AppendLine(); }
        if (answer.Caveats.Count > 0) { text.AppendLine("Caveats:"); foreach (var c in answer.Caveats) text.AppendLine("- " + c); text.AppendLine(); }
        text.AppendLine($"Written by {answer.Model} from aggregated numbers; check the figures before acting on them.").AppendLine($"Open in ReapDeep: {link}");
        var result = await email.SendAsync(to, new EmailMessage($"Strategy note for {projectName}: {period.FromText} to {period.ToText ?? "today"}", text.ToString()), "ReapDeep", ct);
        if (result.Error is not null) return result.Error;
        await notes.MarkEmailedAsync(noteId, to, ct);
        return null;
    }
}
