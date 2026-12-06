using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Cohorts;
using ReapDeep.Analytics.Experiments;
using ReapDeep.Analytics.Rfm;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Actions;
using ReapDeep.QueryApi.Alerts;
using ReapDeep.QueryApi.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Catalog;
using ReapDeep.QueryApi.Cohorts;
using ReapDeep.QueryApi.DataQuality;
using ReapDeep.QueryApi.Experiments;
using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.QueryApi.Insights;
using ReapDeep.QueryApi.Metadata;

namespace ReapDeep.QueryApi.Ai;

public static class AiEndpoints
{
    const int MaxBucketsInPrompt = 92;
    const int MaxQuestionLength = 500;
    public static readonly string FilterOperatorList = string.Join(" | ", SqlBuilder.FilterOps.Select(op => $"\"{op}\""));

    internal const string AnswerSchema = """
        JSON schema of your reply: {"summary": string (2-4 sentences), "findings": [string, at most 5], "recommendation": string,
        "caveats": [string, at most 3], "next_steps": [string, at most 3]}.
        """;

    public static void MapAi(this RouteGroupBuilder api)
    {
        api.MapPost("/experiments/{id:long}/explain", ExplainExperiment).RequireEditor();
        api.MapPost("/ai/explain", ExplainInsight).RequireEditor();
        api.MapPost("/ai/query", Query).RequireEditor();
        api.MapPost("/ai/dashboard", Dashboard).RequireEditor();
        api.MapPost("/ai/cohort", Cohort).RequireEditor();
        api.MapPost("/ai/experiment-design", ExperimentDesign).RequireEditor();
        api.MapPost("/ai/digest", Digest).RequireEditor();
        api.MapPost("/ai/schema-suggestions", SchemaSuggestions).RequireEditor();
        api.MapGet("/ai/notes", Notes).RequireUser();
        api.MapGet("/ai/schedule", GetSchedule).RequireUser();
        api.MapPut("/ai/schedule", SetSchedule).RequireManager();
    }

    static async Task<IResult> ExplainExperiment(long id, ProjectContext project, ExperimentRepository experiments, ExperimentService service, AiGateway ai,
        CancellationToken ct)
    {
        if (await experiments.GetAsync(project.ProjectId, id, ct) is not { } x) return ApiResults.NotFound(AiErrors.ExperimentNotFound);
        if (x.StartDate is null) return ApiResults.Conflict(AiErrors.StartExperimentBeforeAskingInterpretationDraft);
        var results = await service.RunAsync(project, x, ct);
        var verdict = ExperimentVerdicts.Decide(results, x.Status);
        var data = new JsonObject
        {
            ["experiment"] = new JsonObject
            {
                ["name"] = x.Name, ["description"] = x.Description, ["status"] = x.Status, ["flag"] = x.FlagKey,
                ["control_variant"] = x.ControlVariant, ["start_date"] = x.StartDate?.ToString("yyyy-MM-dd"), ["end_date"] = x.EndDate?.ToString("yyyy-MM-dd"),
                ["metric"] = JsonSerializer.SerializeToNode(x.Metric, ReapDeep.Analytics.Experiments.ExperimentJsonContext.Default.ExperimentMetric),
            },
            ["results"] = JsonSerializer.SerializeToNode(results with { TookMs = 0 }, AppJsonContext.Default.ExperimentResults),
            ["verdict"] = new JsonObject { ["decision"] = verdict.Decision, ["variant"] = verdict.Variant, ["reason"] = verdict.Reason },
        };
        var reply = await ai.AskAsync(project, AiFeatures.ExperimentExplain, AiTasks.Experiment, $"""
            Task: explain the result of an A/B test to the store team. "results" holds the statistics computed by ReapDeep: persons and
            conversions per variant, the difference to the control with its interval, the relative lift, the p-value and the
            sample ratio check. "results.analysis" gives the mode and correction. In fixed mode the p-value and interval are fixed-horizon;
            in sequential mode the p-value is always valid for repeated looks and the interval is a confidence sequence. A correction of
            holm or bh means adjusted_p_value controls the significant flag; explain that. Bayesian probabilities
            (probability_to_beat_control, probability_to_be_best) and credible intervals may be quoted too. "verdict" was decided by fixed
            rules from these numbers: explain it and never contradict it.
            Say what the difference means in practice, how sure we can be, and what could make the result misleading (a still-running
            experiment looked at early, small samples, novelty effects, a sample ratio warning). In next_steps suggest follow-up experiments.
            {AnswerSchema}
            """, data, null, ct);
        return ApiResults.Ok(AiParse.Answer(reply, verdict), AppJsonContext.Default.AiAnswer);
    }

    static async Task<IResult> ExplainInsight(AiExplainRequest req, ProjectContext project, TrendService trends, FunnelService funnels, RetentionService retention,
        AiGateway ai, CancellationToken ct)
    {
        var kind = Ensure.OneOf(req.Kind, "kind", "trends", "funnels", "retention");
        Ensure.That(req.Query is { ValueKind: JsonValueKind.Object }, AiErrors.QueryMustAnalysisRequestObject);
        var raw = req.Query!.Value.GetRawText();
        var (result, meaning, from, to) = kind switch
        {
            "trends" => await TrendPart(raw),
            "funnels" => await FunnelPart(raw),
            _ => await RetentionPart(raw),
        };
        var data = new JsonObject
        {
            ["date_from"] = from ?? DefaultFrom(project, kind == "trends" ? 7 : 30),
            ["date_to"] = to ?? "today",
            ["timezone"] = project.TimeZoneId,
            ["what_the_numbers_count"] = meaning,
            ["result"] = result,
        };

        async Task<(JsonNode, string, string?, string?)> TrendPart(string json)
        {
            var r = Parse(json, AppJsonContext.Default.TrendRequest);
            return (TrendData(await trends.RunAsync(project, r, ct)),
                "total = number of events; unique_users = distinct persons; sum, avg, median, p90, min, max aggregate the numeric property; formula series combine the lettered series; previous_period rows cover the same length right before the range",
                r.DateFrom, r.DateTo);
        }
        async Task<(JsonNode, string, string?, string?)> FunnelPart(string json)
        {
            var r = Parse(json, AppJsonContext.Default.FunnelRequest);
            var response = await funnels.RunAsync(project, r, ct);
            var node = JsonSerializer.SerializeToNode(response with { TookMs = 0 }, AppJsonContext.Default.FunnelResponse)!.AsObject();
            node["computed_weakest_steps"] = new JsonArray(response.Results.Take(10).Select(x => x.Steps.Skip(1).OrderBy(st => st.ConversionFromPrevious).FirstOrDefault() is { } w
                ? (JsonNode?)new JsonObject
                {
                    ["breakdown"] = x.BreakdownValue, ["step"] = w.Step, ["from_event"] = x.Steps[w.Step - 2].Event, ["to_event"] = w.Event,
                    ["conversion_from_previous"] = Math.Round(w.ConversionFromPrevious, 4),
                }
                : null).ToArray());
            return (node,
                "count = distinct persons who did the steps in this order within window_seconds of the first step; conversion values are fractions (0.5 = 50%); times are seconds; computed_weakest_steps is the step with the lowest conversion from the previous step, computed by ReapDeep: use it as the weakest step",
                r.DateFrom, r.DateTo);
        }
        async Task<(JsonNode, string, string?, string?)> RetentionPart(string json)
        {
            var r = Parse(json, AppJsonContext.Default.RetentionRequest);
            return (JsonSerializer.SerializeToNode((await retention.RunAsync(project, r, ct)) with { TookMs = 0 }, AppJsonContext.Default.RetentionResponse)!,
                "size = persons who did the start event in that period; counts[n] = how many of them did the return event n periods later; average values are fractions",
                r.DateFrom, r.DateTo);
        }
        var reply = await ai.AskAsync(project, AiFeatures.InsightExplain, AiTasks.Insight, $"""
            Task: explain a {kind} chart from ReapDeep to the store team. Point out the largest changes, peaks, drops, the weakest funnel step or
            the retention pattern, and compare with the previous period when it is given. Say when numbers are too small to mean much.
            The recommendation is one concrete thing to look at or try next.
            {AnswerSchema}
            """, data, null, ct);
        return ApiResults.Ok(AiParse.Answer(reply), AppJsonContext.Default.AiAnswer);
    }

    static async Task<IResult> Query(AiQueryRequest req, ProjectContext project, MetadataRepository metadata, ActionRepository actions,
        TrendService trends, FunnelService funnels, AiGateway ai, CancellationToken ct)
    {
        var question = Ensure.NotBlank(req.Question, "question", MaxQuestionLength);
        string? contextKind = null;
        JsonElement? contextQuery = null;
        var history = new List<string>();
        if (req.Context is { } context)
        {
            contextKind = AiQueryContextRules.Kind(context.Kind);
            contextQuery = AiQueryContextRules.Query(context.Query);
            history = AiQueryContextRules.History(context.History);
            try
            {
                if (contextKind == "trends")
                    await trends.ValidateAsync(project, JsonSerializer.Deserialize(contextQuery.Value.GetRawText(), AppJsonContext.Default.TrendRequest)
                        ?? throw new JsonException("empty"), ct);
                else
                    await funnels.ValidateAsync(project, JsonSerializer.Deserialize(contextQuery.Value.GetRawText(), AppJsonContext.Default.FunnelRequest)
                        ?? throw new JsonException("empty"), ct);
            }
            catch (JsonException)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, AiErrors.InvalidContext("query is not a valid request"));
            }
            catch (ValidationException e)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, AiErrors.InvalidContext(e.Error.Message));
            }
        }

        var meta = await metadata.GetAsync(project.ProjectId, ct);
        var actionNames = (await actions.ListAsync(project.ProjectId, ct)).Select(a => a.Name).ToList();
        var events = meta.Events.OrderByDescending(e => e.LastSeenAt).Select(e => e.Name).Take(150).ToList();
        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, project.TimeZone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var data = new JsonObject
        {
            ["today"] = today,
            ["timezone"] = project.TimeZoneId,
            ["events"] = new JsonArray(events.Select(e => (JsonNode?)e).ToArray()),
            ["actions"] = new JsonArray(actionNames.Select(a => (JsonNode?)a).ToArray()),
            ["event_properties"] = new JsonArray(meta.EventProperties.Select(p => (JsonNode?)p.Name).Take(100).ToArray()),
            ["event_columns"] = new JsonArray(meta.EventColumns.Select(c => (JsonNode?)c).ToArray()),
            ["known_values"] = new JsonObject { ["$device_type"] = new JsonArray("Desktop", "Mobile", "Tablet") },
            ["person_properties"] = new JsonArray(meta.PersonProperties.Select(p => (JsonNode?)p.Name).Take(60).ToArray()),
        };
        if (contextKind is not null && contextQuery is { } previous)
            data["context"] = new JsonObject
            {
                ["kind"] = contextKind,
                ["query"] = JsonNode.Parse(previous.GetRawText()),
                ["history"] = new JsonArray(history.Select(h => (JsonNode?)h).ToArray()),
            };
        var contextInstructions = contextKind is null ? "" : """

            The user asks a follow-up about the previous query in data.context.query (kind data.context.kind); data.context.history
            holds earlier questions, oldest first. Return the FULL new definition, not a diff: change only what the follow-up asks and
            keep events, dates and filters otherwise. "compare with last month" or "previous period" means compare: true for trends
            (a previous equal-length window; say so in explanation). "weekly", "daily" or "monthly" means interval. "break down by X" or
            "mobile vs desktop" means breakdown with a known property from data.event_columns or data.event_properties; never invent one.
            "only X" means add a filter. If the follow-up is impossible for the kind (for example weekly on a funnel), you may switch to
            trends with the same events if that is meaningful; otherwise return the previous query unchanged and explain in explanation
            what is not possible.
            """;
        var reply = await ai.AskAsync(project, AiFeatures.Query, AiTasks.Query, $$$"""
            Task: turn the question into one ReapDeep analysis request. Use only event names from data.events (or action names from
            data.actions as {"action": name} instead of {"event": name}). Event filters and breakdowns use names from data.event_columns
            (device, browser, OS, page, referrer and UTM columns, for example "$device_type") or data.event_properties; person filters use
            data.person_properties. Use the exact spelling of data.known_values (for example "Mobile").
            Reply with {"kind": "trends" | "funnels", "explanation": string (one sentence), "query": object}.
            trends query: {"series": [{"event": name, "metric": "total" | "unique_users" | "sum" | "avg" | "median" | "p90" | "min" | "max",
              "property": numeric event property, only for sum, avg, median, p90, min, max}], "interval": "hour" | "day" | "week" | "month",
              "date_from": "YYYY-MM-DD", "date_to": "YYYY-MM-DD", "filters": [{"scope": "event" | "person", "property": name,
              "op": {{{FilterOperatorList}}}, "value": value}], "breakdown": {"scope": "event" | "person", "property": name}}
            funnels query: {"steps": [{"event": name}, ...2 to 8 steps], "window_seconds": seconds, "date_from": "YYYY-MM-DD", "date_to": "YYYY-MM-DD",
              "filters": [...as above], "breakdown": {...as above}}
            Leave out optional fields you do not need. Without a time in the question use the last 30 days ending today (data.today).
            Use a funnel for conversion between steps, a trend for counts over time.
            {{{contextInstructions}}}
            """, data, question, ct);

        var kind = AiParse.Text(reply.Json, "kind", 20);
        if (kind is not ("trends" or "funnels") || !reply.Json.TryGetProperty("query", out var query) || query.ValueKind != JsonValueKind.Object)
            return ApiResults.Error(StatusCodes.Status422UnprocessableEntity, AiErrors.ModelCouldTurnQuestionIntoTrend);
        var known = events.Concat(meta.Events.Select(e => e.Name)).ToHashSet(StringComparer.Ordinal);
        var eventProps = meta.EventProperties.Select(p => p.Name).Concat(meta.EventColumns).ToHashSet(StringComparer.Ordinal);
        var personProps = meta.PersonProperties.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var unknown = AiQueryRules.UnknownNames(kind, query, known, actionNames, eventProps, personProps);
        if (unknown.Count > 0)
            return ApiResults.Error(StatusCodes.Status422UnprocessableEntity, AiErrors.UnknownNamesInAnswer(string.Join(", ", unknown.Take(5))));
        try
        {
            if (kind == "trends")
                await trends.ValidateAsync(project, JsonSerializer.Deserialize(query.GetRawText(), AppJsonContext.Default.TrendRequest)
                    ?? throw new JsonException("empty"), ct);
            else
                await funnels.ValidateAsync(project, JsonSerializer.Deserialize(query.GetRawText(), AppJsonContext.Default.FunnelRequest)
                    ?? throw new JsonException("empty"), ct);
        }
        catch (JsonException)
        {
            return ApiResults.Error(StatusCodes.Status422UnprocessableEntity, AiErrors.InvalidQuery("query is not a valid request"));
        }
        catch (ValidationException e)
        {
            return ApiResults.Error(StatusCodes.Status422UnprocessableEntity, AiErrors.InvalidQuery(e.Error.Message));
        }
        return ApiResults.Ok(new AiQueryAnswer(kind, query, AiParse.Text(reply.Json, "explanation", 300) ?? "", reply.Model, reply.Cached),
            AppJsonContext.Default.AiQueryAnswer);
    }

    static async Task<IResult> Dashboard(AiDashboardRequest req, ProjectContext project, MetadataRepository metadata, ActionRepository actions,
        TrendService trends, FunnelService funnels, RetentionService retention, AiGateway ai, CancellationToken ct)
    {
        var request = Ensure.NotBlank(req.Request, "request", MaxQuestionLength);
        var meta = await metadata.GetAsync(project.ProjectId, ct);
        var actionNames = (await actions.ListAsync(project.ProjectId, ct)).Select(a => a.Name).ToList();
        var events = meta.Events.OrderByDescending(e => e.LastSeenAt).Select(e => e.Name).Take(150).ToList();
        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, project.TimeZone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var data = new JsonObject
        {
            ["today"] = today,
            ["timezone"] = project.TimeZoneId,
            ["events"] = new JsonArray(events.Select(e => (JsonNode?)e).ToArray()),
            ["actions"] = new JsonArray(actionNames.Select(a => (JsonNode?)a).ToArray()),
            ["event_properties"] = new JsonArray(meta.EventProperties.Select(p => (JsonNode?)p.Name).Take(100).ToArray()),
            ["event_columns"] = new JsonArray(meta.EventColumns.Select(c => (JsonNode?)c).ToArray()),
            ["known_values"] = new JsonObject { ["$device_type"] = new JsonArray("Desktop", "Mobile", "Tablet") },
            ["person_properties"] = new JsonArray(meta.PersonProperties.Select(p => (JsonNode?)p.Name).Take(60).ToArray()),
        };
        var reply = await ai.AskAsync(project, AiFeatures.Query, AiTasks.Dashboard, $$$"""
            Task: design a dashboard that answers the request in "question". Use only event names from data.events (or action names from
            data.actions as {"action": name} instead of {"event": name}). Event filters and breakdowns use names from data.event_columns
            (device, browser, OS, page, referrer and UTM columns, for example "$device_type") or data.event_properties; person filters use
            data.person_properties. Use the exact spelling of data.known_values (for example "Mobile").
            Reply with {"name": string, "insights": [{"name": string, "kind": "trends" | "funnels" | "retention", "query": object}]}.
            Return 2-8 insights that answer the request.
            trends query: {"series": [{"event": name, "metric": "total" | "unique_users" | "sum" | "avg" | "median" | "p90" | "min" | "max",
              "property": numeric event property, only for sum, avg, median, p90, min, max}], "interval": "hour" | "day" | "week" | "month",
              "filters": [{"scope": "event" | "person", "property": name, "op": {{{FilterOperatorList}}}, "value": value}],
              "breakdown": {"scope": "event" | "person", "property": name}, "compare": true | false}
            funnels query: {"steps": [{"event": name} or {"action": name}, ...2 to 8 steps], "window_seconds": seconds,
              "filters": [...as above], "breakdown": {...as above}}
            retention query: {"start_event": name, "return_event": name, "period": "day" | "week", "periods": 1 to 30,
              "filters": [...as above]}
            Leave out optional fields you do not need. Do not include date_from or date_to; the dashboard range supplies the dates.
            Names are at most 200 characters. A dashboard needs at least two insights.
            """, data, request, ct);

        var name = AiParse.Text(reply.Json, "name", 200)?.Trim();
        if (string.IsNullOrEmpty(name)) name = "AI dashboard draft";
        var (from, to) = DefaultRange(project);
        var known = events.Concat(meta.Events.Select(e => e.Name)).ToHashSet(StringComparer.Ordinal);
        var eventProps = meta.EventProperties.Select(p => p.Name).Concat(meta.EventColumns).ToHashSet(StringComparer.Ordinal);
        var personProps = meta.PersonProperties.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var insights = new List<DashboardDraftInsight>();
        var warnings = new List<DashboardDraftWarning>();
        if (reply.Json.TryGetProperty("insights", out var proposed) && proposed.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in proposed.EnumerateArray())
            {
                if (insights.Count >= DashboardDraftRules.MaxInsights) break;
                if (item.ValueKind != JsonValueKind.Object)
                {
                    warnings.Add(DashboardDraftRules.Warning(null, "insight is not an object"));
                    continue;
                }
                var insightName = AiParse.Text(item, "name", 200)?.Trim();
                var kind = AiParse.Text(item, "kind", 20)?.Trim();
                if (string.IsNullOrEmpty(insightName))
                {
                    warnings.Add(DashboardDraftRules.Warning(insightName, "name is required"));
                    continue;
                }
                if (kind is null || !DashboardDraftRules.Kinds.Contains(kind))
                {
                    warnings.Add(DashboardDraftRules.Warning(insightName, "kind must be trends, funnels or retention"));
                    continue;
                }
                if (!item.TryGetProperty("query", out var query) || query.ValueKind != JsonValueKind.Object)
                {
                    warnings.Add(DashboardDraftRules.Warning(insightName, "query must be a JSON object"));
                    continue;
                }
                var unknown = AiQueryRules.UnknownNames(kind, query, known, actionNames, eventProps, personProps);
                if (unknown.Count > 0)
                {
                    warnings.Add(DashboardDraftRules.Warning(insightName,
                        AiErrors.UnknownNamesInAnswer(string.Join(", ", unknown.Take(5))).Message));
                    continue;
                }
                try
                {
                    if (kind == "trends")
                    {
                        var typed = JsonSerializer.Deserialize(query.GetRawText(), AppJsonContext.Default.TrendRequest) ?? throw new JsonException("empty");
                        await trends.ValidateAsync(project, typed with { DateFrom = from, DateTo = to }, ct);
                        insights.Add(new DashboardDraftInsight(insightName, kind, DashboardDraftRules.TrendSaved(typed)));
                    }
                    else if (kind == "funnels")
                    {
                        var typed = JsonSerializer.Deserialize(query.GetRawText(), AppJsonContext.Default.FunnelRequest) ?? throw new JsonException("empty");
                        await funnels.ValidateAsync(project, typed with { DateFrom = from, DateTo = to }, ct);
                        insights.Add(new DashboardDraftInsight(insightName, kind, DashboardDraftRules.FunnelSaved(typed)));
                    }
                    else
                    {
                        var typed = JsonSerializer.Deserialize(query.GetRawText(), AppJsonContext.Default.RetentionRequest) ?? throw new JsonException("empty");
                        await retention.ValidateAsync(project, typed with { DateFrom = from, DateTo = to }, ct);
                        insights.Add(new DashboardDraftInsight(insightName, kind, DashboardDraftRules.RetentionSaved(typed)));
                    }
                }
                catch (JsonException)
                {
                    warnings.Add(DashboardDraftRules.Warning(insightName, "query is not a valid request"));
                }
                catch (ValidationException e)
                {
                    warnings.Add(DashboardDraftRules.Warning(insightName, e.Error.Message));
                }
                catch (ApiException e)
                {
                    warnings.Add(DashboardDraftRules.Warning(insightName, e.Error.Message));
                }
            }
        }
        if (insights.Count < DashboardDraftRules.MinInsights)
            return ApiResults.Error(StatusCodes.Status422UnprocessableEntity, AiErrors.InvalidDashboardDraft);
        return ApiResults.Ok(new DashboardDraftResponse(name, insights, warnings, reply.Model, reply.Cached),
            AppJsonContext.Default.DashboardDraftResponse);
    }

    static (string From, string To) DefaultRange(ProjectContext project)
    {
        var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, project.TimeZone).Date;
        return (today.AddDays(-29).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    static async Task<IResult> ExperimentDesign(ExperimentDesignRequest req, ProjectContext project, MetadataRepository metadata,
        FunnelService funnels, AiGateway ai, CancellationToken ct)
    {
        var hypothesis = Ensure.NotBlank(req.Hypothesis, "hypothesis", 1000);
        var minimumEffect = Ensure.InRange(req.MinimumEffect ?? 0.1, 0.01, 1, "minimum_effect");
        var variants = Ensure.InRange(req.Variants ?? 2, 2, 5, "variants");
        var meta = await metadata.GetAsync(project.ProjectId, ct);
        var events = meta.Events.OrderByDescending(e => e.LastSeenAt).Select(e => e.Name).Take(150).ToList();
        var data = new JsonObject { ["events"] = new JsonArray(events.Select(e => (JsonNode?)e).ToArray()) };
        var reply = await ai.AskAsync(project, AiFeatures.ExperimentExplain, AiTasks.ExperimentDesign, ExperimentDesignRules.Instructions, data, hypothesis, ct);
        ExperimentDesignSuggestion suggestion;
        try
        {
            suggestion = ExperimentDesignRules.Parse(reply.Json, events);
        }
        catch (ValidationException e)
        {
            return ApiResults.Error(StatusCodes.Status422UnprocessableEntity, e.Error);
        }

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, project.TimeZone));
        var from = today.AddDays(-ExperimentDesignRules.WindowDays);
        var to = today.AddDays(-1);
        var request = new FunnelRequest(
            [new FunnelStep(suggestion.EntryEvent, null), new FunnelStep(suggestion.GoalEvent, null)],
            from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ExperimentDesignRules.WindowSeconds, null, null, 1, false);
        var funnel = await funnels.RunAsync(project, request, ct);
        var result = funnel.Results.FirstOrDefault();
        var entered = result?.Steps.Count > 0 ? result.Steps[0].Count : 0;
        var converted = result?.Steps.Count > 1 ? result.Steps[1].Count : 0;
        var math = ExperimentDesignRules.Compute(entered, converted, minimumEffect, variants);
        var primary = new ExperimentMetric(MetricKinds.Funnel, Steps: [suggestion.EntryEvent, suggestion.GoalEvent], WindowSeconds: ExperimentDesignRules.WindowSeconds);
        var secondary = suggestion.SecondaryEvents.Select(e => new ExperimentMetric(MetricKinds.Conversion, e)).ToList();
        var answer = new ExperimentDesignAnswer(
            suggestion.Name, suggestion.EntryEvent, suggestion.GoalEvent, suggestion.SecondaryEvents, suggestion.Rationale,
            math.BaselineRate, math.DailyTraffic, math.SampleSizePerVariant, math.TotalSample, math.EstimatedDays, math.Warnings,
            new ExperimentDesignAssumptions(ExperimentDesignRules.Alpha, ExperimentDesignRules.Power, minimumEffect, variants, ExperimentDesignRules.WindowDays),
            primary, secondary, reply.Model, reply.Cached);
        return ApiResults.Ok(answer, AppJsonContext.Default.ExperimentDesignAnswer);
    }

    static async Task<IResult> Cohort(AiCohortRequest req, ProjectContext project, MetadataRepository metadata, ActionRepository actions,
        CohortService cohorts, AiGateway ai, CancellationToken ct)
    {
        var sentence = Ensure.NotBlank(req.Sentence, "sentence", MaxQuestionLength);
        var meta = await metadata.GetAsync(project.ProjectId, ct);
        var actionNames = (await actions.ListAsync(project.ProjectId, ct)).Select(a => a.Name).ToList();
        var data = new JsonObject
        {
            ["events"] = new JsonArray(meta.Events.OrderByDescending(e => e.LastSeenAt).Select(e => (JsonNode?)e.Name).Take(150).ToArray()),
            ["actions"] = new JsonArray(actionNames.Select(a => (JsonNode?)a).ToArray()),
            ["event_properties"] = new JsonArray(meta.EventProperties.Select(p => (JsonNode?)p.Name).Take(100).ToArray()),
            ["event_columns"] = new JsonArray(meta.EventColumns.Select(c => (JsonNode?)c).ToArray()),
            ["person_properties"] = new JsonArray(meta.PersonProperties.Select(p => (JsonNode?)p.Name).Take(60).ToArray()),
            ["rfm_segments"] = new JsonArray(RfmSegments.Keys.Select(s => (JsonNode?)s).ToArray()),
            ["condition_types"] = new JsonArray(ConditionTypes.All.Select(t => (JsonNode?)t).ToArray()),
            ["filter_operators"] = new JsonArray(SqlBuilder.FilterOps.Select(op => (JsonNode?)op).ToArray()),
        };
        var reply = await ai.AskAsync(project, AiFeatures.Query, AiTasks.Cohort, """
            Task: turn the sentence into one ReapDeep cohort definition. Use only event names from data.events, action names from data.actions,
            event property names from data.event_columns or data.event_properties, person property names from data.person_properties, RFM segment
            keys from data.rfm_segments and filter operators from data.filter_operators. Never invent a property value that the sentence does not
            contain. A condition type must be one of data.condition_types. Use at most 5 conditions per group and at most 3 groups.
            within_days must be 1..90. A performed_event or not_performed_event condition needs event, or action instead of event. A performed_event
            condition also takes count_op ("gte" | "lte" | "eq"), count (1..10000) and optional filters (scope "event"). A person_property condition
            takes property, op and optional value. An rfm_segment condition takes segments, event (default "purchase") and within_days (90, 180 or 365).
            A funnel condition takes 2..8 steps, outcome ("dropped" | "converted"), step, window_seconds (60..7776000), within_days and optional
            step_filters (one list per step, scope "event").
            Reply with one JSON object: {"name": string (at most 80 characters), "definition": {"groups": [{"conditions": [...]}]}, "explanation": string}.
            """, data, sentence, ct);

        if (!reply.Json.TryGetProperty("definition", out var raw) || raw.ValueKind != JsonValueKind.Object)
            return ApiResults.Error(StatusCodes.Status422UnprocessableEntity, AiErrors.InvalidCohortDefinition("definition is missing or not an object"));
        CohortDefinition? definition;
        try
        {
            definition = JsonSerializer.Deserialize(raw.GetRawText(), CohortJsonContext.Default.CohortDefinition);
        }
        catch (JsonException e)
        {
            return ApiResults.Error(StatusCodes.Status422UnprocessableEntity, AiErrors.InvalidCohortDefinition(e.Message));
        }
        if (definition is null)
            return ApiResults.Error(StatusCodes.Status422UnprocessableEntity, AiErrors.InvalidCohortDefinition("definition is empty"));
        try
        {
            var normalized = await cohorts.NormalizeAsync(project, definition, ct);
            await cohorts.ValidateReferencesAsync(project, normalized, ct);
            var name = AiGateway.Truncate(AiParse.Text(reply.Json, "name", 79) ?? "", 79).Trim();
            if (name.Length == 0) name = "AI cohort";
            var answer = new AiCohortAnswer(name, normalized, AiParse.Text(reply.Json, "explanation", 300) ?? "", reply.Model, reply.Cached);
            return ApiResults.Ok(answer, AppJsonContext.Default.AiCohortAnswer);
        }
        catch (ValidationException e)
        {
            return ApiResults.Error(StatusCodes.Status422UnprocessableEntity, AiErrors.InvalidCohortDefinition(e.Error.Message));
        }
        catch (ApiException e)
        {
            return ApiResults.Error(StatusCodes.Status422UnprocessableEntity, AiErrors.InvalidCohortDefinition(e.Error.Message));
        }
    }

    static async Task<IResult> Digest(ProjectContext project, DigestService digests, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, project.TimeZone));
        var (answer, _) = await digests.WriteAsync(project, DigestRules.OnDemand(today), "manual", ct);
        return ApiResults.Ok(answer, AppJsonContext.Default.AiAnswer);
    }

    static async Task<IResult> SchemaSuggestions(ProjectContext project, DataQualityRepository definitions, AiGateway ai, CancellationToken ct)
    {
        var report = await definitions.GetSchemaAsync(project.ProjectId, DateTime.UtcNow.AddDays(-90), ct);
        var events = report.MissingDescriptions.Events.Take(60).ToList();
        var properties = report.MissingDescriptions.Properties.Take(40).ToList();
        var pairs = report.SimilarEvents;
        var data = new JsonObject
        {
            ["events"] = new JsonArray(events.Select(e => (JsonNode?)e).ToArray()),
            ["properties"] = new JsonArray(properties.Select(p => (JsonNode?)$"{p.Scope}:{p.Name}").ToArray()),
            ["similar_events"] = new JsonArray(pairs.Select(p => (JsonNode?)new JsonObject { ["a"] = p.A, ["b"] = p.B }).ToArray()),
        };
        var reply = await ai.AskAsync(project, AiFeatures.InsightExplain, AiTasks.SchemaSuggestions, """
            Task: suggest short descriptions for event and property definitions and notes for similar event names.
            data.events contains event names without a description; data.properties contains "scope:name" entries without a
            description; data.similar_events contains pairs found by ReapDeep. Use only these names. Never invent names.
            You do not receive property values, persons or page content.
            Reply with one JSON object:
            {"descriptions":[{"kind":"event"|"property","scope":"event"|"person" (property only),"name":string,
              "description":string at most 200 chars}],
             "merge_notes":[{"a":string,"b":string,"note":string at most 200 chars}],
             "sensitive_names":[{"scope":"event"|"person","name":string,"reason":string at most 200 chars}]}
            Only include merge notes for pairs present in data.similar_events. Only flag a sent property when its NAME looks
            personal (e-mail, phone, national id, card, address); never claim to have seen a value.
            """, data, null, ct);
        return ApiResults.Ok(SchemaSuggestionRules.Parse(reply.Json, events, properties, pairs, reply.Model, reply.Cached),
            AppJsonContext.Default.SchemaSuggestionsResponse);
    }

    static async Task<IResult> Notes(ProjectContext project, DigestRepository notes, CancellationToken ct) =>
        ApiResults.Ok(new AiNotesResponse(await notes.ListNotesAsync(project.ProjectId, 20, ct)), AppJsonContext.Default.AiNotesResponse);

    static async Task<IResult> GetSchedule(ProjectContext project, DigestRepository schedules, EmailSender email, CancellationToken ct) =>
        ApiResults.Ok(ScheduleResponse(project, await schedules.GetScheduleAsync(project.ProjectId, ct), email), AppJsonContext.Default.DigestScheduleResponse);

    static async Task<IResult> SetSchedule(DigestScheduleBody req, ProjectContext project, DigestRepository schedules, EmailSender email, CancellationToken ct)
    {
        var (frequency, weekday, monthDay, hour) = DigestRules.Validate(req);
        if (frequency == DigestRules.Off)
        {
            await schedules.DeleteScheduleAsync(project.ProjectId, ct);
            return await GetSchedule(project, schedules, email, ct);
        }
        string[] to = req.EmailTo is { Count: > 0 } list ? EmailSender.ParseRecipients(list) : [];
        Ensure.That(to.Length == 0 || email.Configured, AiErrors.EMailDeliveryNeedsSmtpServer);
        var next = DigestRules.NextRunUtc(frequency, weekday, monthDay, hour, project.TimeZone, DateTime.UtcNow);
        await schedules.SaveScheduleAsync(project.ProjectId, frequency, weekday, monthDay, hour, to, next, ct);
        return await GetSchedule(project, schedules, email, ct);
    }

    static DigestScheduleResponse ScheduleResponse(ProjectContext project, DigestRepository.ScheduleRecord? s, EmailSender email) => s is null
        ? new(DigestRules.Off, 1, 1, 9, [], null, null, null, project.TimeZoneId, email.Configured)
        : new(s.Frequency, s.Weekday, s.MonthDay, s.Hour, DigestRepository.Split(s.EmailTo), s.NextRunAt, s.LastRunAt, s.LastError, project.TimeZoneId, email.Configured);

    static T Parse<T>(string json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        try
        {
            return JsonSerializer.Deserialize(json, type) ?? throw new ValidationException(AiErrors.QueryEmpty);
        }
        catch (JsonException e)
        {
            throw new ValidationException(AiErrors.InvalidQuery(e.Message));
        }
    }

    static JsonNode TrendData(TrendResponse r) => new JsonObject
    {
        ["interval"] = r.Interval,
        ["timezone"] = r.Timezone,
        ["series"] = new JsonArray(r.Results.Take(20).Select(s =>
        {
            var points = s.Data;
            var max = points.Count == 0 ? null : points.MaxBy(p => p.Count);
            var min = points.Count == 0 ? null : points.MinBy(p => p.Count);
            var o = new JsonObject
            {
                ["event"] = s.Event, ["series"] = s.Series, ["metric"] = s.Metric, ["breakdown"] = s.BreakdownValue,
                ["previous_period"] = s.Compare is not null, ["total"] = s.Total, ["buckets"] = points.Count,
                ["first"] = points.FirstOrDefault()?.Count, ["last"] = points.LastOrDefault()?.Count,
                ["max"] = max?.Count, ["max_at"] = max?.Bucket, ["min"] = min?.Count, ["min_at"] = min?.Bucket,
            };
            if (points.Count <= MaxBucketsInPrompt)
                o["values"] = new JsonArray(points.Select(p => (JsonNode?)new JsonArray(p.Bucket, p.Count)).ToArray());
            return (JsonNode?)o;
        }).ToArray()),
    };

    static string DefaultFrom(ProjectContext project, int days) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, project.TimeZone).Date.AddDays(1 - days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
