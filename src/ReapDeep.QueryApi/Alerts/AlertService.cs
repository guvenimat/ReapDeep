using System.Security.Cryptography;
using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Rfm;
using ReapDeep.QueryApi.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.QueryApi.Insights;

namespace ReapDeep.QueryApi.Alerts;

public sealed class AlertService(AlertRepository alerts, InsightRepository insights, TrendService trends, FunnelService funnels, RfmService rfm,
    WebAnalyticsService web, WebhookSender webhooks, EmailSender email, AlertOptions options, ILogger<AlertService> log,
    ReapDeep.QueryApi.Notifications.NotificationRepository notifications, RootCauseService rootCause)
{
    readonly IReadOnlyList<TimeSpan> _retryDelays = AlertRules.ParseDelays(options.RetryDelaysSeconds);

    public const int MaxAlertsPerProject = 50;

    sealed record Measurement(double Value, double? Previous, DateTime Now, InsightRow Insight);

    public async Task<AlertRow> CreateAsync(ProjectContext project, AlertBody req, CancellationToken ct)
    {
        var (name, insight, metric, condition, threshold, window, target, dimensions) = await ValidateAsync(project, req, ct);
        Ensure.That((await alerts.ListAsync(project.ProjectId, ct)).Count < MaxAlertsPerProject, AlertErrors.TooManyAlerts(MaxAlertsPerProject));
        var secret = "whsec_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var id = await alerts.CreateAsync(project.ProjectId, name, insight.Id, metric, condition, threshold, window, target, secret, req.Enabled ?? true,
            project.UserId!.Value, Serialize(dimensions), ct);
        return (await alerts.GetAsync(project.ProjectId, id, ct))!.ToContract(withSecret: true);
    }

    public async Task<AlertRow?> UpdateAsync(ProjectContext project, long id, AlertBody req, CancellationToken ct)
    {
        if (await alerts.GetAsync(project.ProjectId, id, ct) is not { } current) return null;
        var channel = req.Channel ?? current.Channel;
        var sameChannel = channel == current.Channel;
        var merged = new AlertBody(req.Name ?? current.Name, req.InsightId ?? current.InsightId, req.Condition ?? current.Condition,
            req.Threshold ?? current.Threshold, req.Window ?? current.WindowUnit, req.WebhookUrl ?? (sameChannel ? current.WebhookUrl : null),
            req.Enabled ?? current.Enabled, channel, req.EmailTo ?? (sameChannel ? current.EmailTo?.ToList() : null),
            req.Metric ?? current.Metric, req.RootCauseDimensions ?? current.DimensionList());
        var (name, insight, metric, condition, threshold, window, target, dimensions) = await ValidateAsync(project, merged, ct);
        var rulesChanged = insight.Id != current.InsightId || metric != current.Metric || condition != current.Condition || threshold != current.Threshold ||
                           window != current.WindowUnit;
        await alerts.UpdateAsync(project.ProjectId, id, name, insight.Id, metric, condition, threshold, window, target, merged.Enabled!.Value, rulesChanged,
            Serialize(dimensions), ct);
        return (await alerts.GetAsync(project.ProjectId, id, ct))!.ToContract(withSecret: true);
    }

    static string Serialize(List<RootCauseDimension> dimensions) =>
        JsonSerializer.Serialize(dimensions, AppJsonContext.Default.ListRootCauseDimension);

    public async Task<AlertCheckResponse?> CheckNowAsync(ProjectContext project, long id, CancellationToken ct) =>
        await alerts.GetAsync(project.ProjectId, id, ct) is { } alert ? await EvaluateAsync(alert, ct) : null;

    internal async Task<AlertCheckResponse> EvaluateAsync(AlertRepository.AlertRecord alert, CancellationToken ct)
    {
        var next = DateTime.UtcNow + AlertRules.CheckEvery(alert.WindowUnit, alert.Metric);
        var project = ProjectContext.Create(alert.ProjectId, alert.TimeZone, null, null, log);
        Measurement measurement;
        try
        {
            measurement = await MeasureAsync(alert, project, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "Alert {Alert} could not be evaluated", alert.Id);
            var message = e is ValidationException or InsightGoneException ? e.Message : "The insight query failed";
            AlertEventRow? errorEvent = alert.State == AlertRules.Error
                ? null
                : await alerts.AddEventAsync(alert.Id, alert.ProjectId, AlertRules.Error, null, null, message, null, null, ct);
            if (errorEvent is not null)
                await notifications.AddAsync(alert.ProjectId, ReapDeep.QueryApi.Notifications.NotificationKinds.AlertError,
                    $"Alert \"{alert.Name}\" could not be checked", message, "#/alerts", ct);
            await alerts.SaveResultAsync(alert.Id, AlertRules.Error, null, null, message, next, ct);
            return new AlertCheckResponse(AlertRules.Error, null, null, message, errorEvent);
        }

        var (value, previous) = (measurement.Value, measurement.Previous);
        var (firing, text) = AlertRules.Evaluate(alert.Condition, alert.Threshold, value, previous);
        var state = firing ? AlertRules.Firing : AlertRules.Ok;
        AlertEventRow? evt = null;
        var kind = AlertRules.Transition(alert.State, firing);
        if (kind is not null)
        {
            var payload = new AlertWebhookPayload(alert.Id, alert.Name, alert.ProjectId, firing ? AlertRules.Firing : AlertRules.Resolved,
                alert.Condition, alert.Threshold, alert.WindowUnit, value, previous, text, new AlertWebhookInsight(alert.InsightId, alert.InsightName), DateTime.UtcNow);
            var body = AlertMessages.Render(alert.Channel, payload);
            var pending = await alerts.AddEventAsync(alert.Id, alert.ProjectId, kind, value, previous, text, body, DateTime.UtcNow + AlertJob.Lease, ct,
                alert.Channel);
            evt = await DeliverAsync(pending.Id, alert.Id, alert.Channel, alert.WebhookUrl, alert.EmailTo, alert.Secret, body, 1, ct);
            await notifications.AddAsync(alert.ProjectId,
                firing ? ReapDeep.QueryApi.Notifications.NotificationKinds.AlertFired : ReapDeep.QueryApi.Notifications.NotificationKinds.AlertResolved,
                firing ? $"Alert \"{alert.Name}\" fired" : $"Alert \"{alert.Name}\" is back to normal", text, "#/alerts", ct);
        }
        await alerts.SaveResultAsync(alert.Id, state, value, previous, null, next, ct);
        if (kind == AlertRules.Fired && evt is not null)
        {
            try
            {
                await rootCause.ComputeAsync(alert, measurement.Insight, project, measurement.Now, evt.Id, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                log.LogWarning(e, "Root cause failed after alert {Alert} fired", alert.Id);
            }
        }
        return new AlertCheckResponse(state, value, previous, text, evt);
    }

    public async Task<(AlertEventRow? Event, ApiError? Error)> RetryAsync(ProjectContext project, long alertId, long eventId, CancellationToken ct)
    {
        if (await alerts.ClaimFailedAsync(project.ProjectId, alertId, eventId, DateTime.UtcNow + AlertJob.Lease, ct) is not { } d)
            return (null, AlertRules.RetryRefusal(await alerts.DeliveryStatusAsync(project.ProjectId, alertId, eventId, ct)));
        return (await DeliverAsync(d.EventId, d.AlertId, d.Channel, d.WebhookUrl, d.EmailTo, d.Secret, d.Payload, d.Attempts + 1, ct), null);
    }

    public async Task<AlertTestResponse?> SendTestAsync(ProjectContext project, AlertTestRequest req, CancellationToken ct)
    {
        AlertRepository.AlertRecord? alert = null;
        if (req.AlertId is { } id && (alert = await alerts.GetAsync(project.ProjectId, id, ct)) is null) return null;
        var channel = Ensure.OneOf(req.Channel ?? alert?.Channel ?? AlertChannels.Webhook, "channel", AlertChannels.All);
        var sameChannel = alert?.Channel == channel;
        var name = string.IsNullOrWhiteSpace(req.Name) ? alert?.Name ?? "New alert" : Ensure.NotBlank(req.Name, "name");
        var body = AlertMessages.Render(channel, AlertMessages.TestPayload(alert?.Id ?? 0, name, project.ProjectId, DateTime.UtcNow));
        WebhookResult result;
        if (channel == AlertChannels.Email)
        {
            Ensure.That(email.Configured, AlertErrors.EmailAlertsNeedSmtpServerAlerts);
            var to = EmailSender.ParseRecipients(req.EmailTo ?? (sameChannel ? alert!.EmailTo?.ToList() : null));
            result = await email.SendAsync(to, body, ct);
        }
        else
        {
            var url = WebhookSender.ParseUrl(req.WebhookUrl ?? (sameChannel ? alert!.WebhookUrl : null));
            await webhooks.CheckDestinationAsync(url, ct);
            var secret = alert?.Secret ?? "whsec_test_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            result = await webhooks.SendAsync(url, secret, body, alert?.Id ?? 0, 0, 1, ct);
        }
        return new AlertTestResponse(result.Error is null, result.Status, result.Error);
    }

    internal async Task<AlertEventRow> DeliverAsync(long eventId, long alertId, string channel, string? url, string[]? emailTo, string secret,
        string payload, int attempt, CancellationToken ct)
    {
        var result = channel switch
        {
            AlertChannels.Email when emailTo is { Length: > 0 } => await email.SendAsync(emailTo, payload, ct),
            AlertChannels.Webhook or AlertChannels.Slack when url is not null => await webhooks.SendAsync(new Uri(url), secret, payload, alertId, eventId, attempt, ct),
            _ => new WebhookResult(null, $"The alert no longer has a {channel} destination", false),
        };
        if (result.Error is null)
            return await alerts.RecordAttemptAsync(eventId, result.Status, null, AlertRules.DeliveryDelivered, null, ct);
        var retryIn = result.Retryable ? AlertRules.RetryAfter(attempt, _retryDelays) : null;
        if (retryIn is null)
            log.LogWarning("Webhook delivery {Delivery} of alert {Alert} failed for good after {Attempts} attempts: {Error}", eventId, alertId, attempt, result.Error);
        return await alerts.RecordAttemptAsync(eventId, result.Status, result.Error,
            retryIn is null ? AlertRules.DeliveryFailed : AlertRules.DeliveryPending, DateTime.UtcNow + retryIn, ct);
    }

    async Task<Measurement> MeasureAsync(AlertRepository.AlertRecord alert, ProjectContext project, CancellationToken ct)
    {
        var insight = await insights.GetAsync(alert.ProjectId, alert.InsightId, ct);
        if (insight is null) throw new InsightGoneException(AlertErrors.InsightMissing);
        var now = DateTime.UtcNow;
        return insight.Kind switch
        {
            "trends" => Measured(await MeasureTrendAsync(alert, insight, project, now, ct), now, insight),
            "funnels" => Measured(await MeasureFunnelAsync(alert, insight, project, now, ct), now, insight),
            "rfm" => new Measurement(await MeasureRfmAsync(alert, insight, project, ct), null, now, insight),
            "web" => Measured(await MeasureWebAsync(alert, insight, project, now, ct), now, insight),
            _ => throw new InsightGoneException(AlertErrors.InsightTrendFunnelRfmAnalysis),
        };
    }

    static Measurement Measured((double Value, double? Previous) value, DateTime now, InsightRow insight) =>
        new(value.Value, value.Previous, now, insight);

    async Task<(double Value, double? Previous)> MeasureTrendAsync(AlertRepository.AlertRecord alert, InsightRow insight, ProjectContext project,
        DateTime now, CancellationToken ct)
    {
        var saved = insight.Query.Deserialize(AppJsonContext.Default.TrendRequest) ?? throw new InsightGoneException(AlertErrors.InsightQuery);
        var req = saved with
        {
            DateFrom = (now - AlertRules.Span(alert.WindowUnit)).ToString("o"),
            DateTo = now.ToString("o"),
            Interval = alert.WindowUnit == "week" ? "day" : "hour",
            Breakdown = null,
            Compare = AlertRules.ComparesPeriods(alert.Condition),
            Explain = false,
        };
        var results = (await trends.RunAsync(project, req, ct)).Results;
        var visible = results.Any(r => r.Metric == TrendService.FormulaMetric) ? results.Where(r => r.Metric == TrendService.FormulaMetric).ToList() : results;
        var current = visible.FirstOrDefault(r => r.Compare is null) ?? throw new InsightGoneException(AlertErrors.InsightReturnedSeries);
        var prev = visible.FirstOrDefault(r => r.Compare is not null && r.Series == current.Series);
        return (current.Total, prev?.Total);
    }

    async Task<(double Value, double? Previous)> MeasureFunnelAsync(AlertRepository.AlertRecord alert, InsightRow insight, ProjectContext project,
        DateTime now, CancellationToken ct)
    {
        var saved = ParseFunnel(insight.Query);
        var span = AlertRules.Span(alert.WindowUnit);
        var current = await FunnelValueAsync(saved, now - span, now);
        var previous = AlertRules.ComparesPeriods(alert.Condition) ? await FunnelValueAsync(saved, now - span - span, now - span) : (double?)null;
        return (current, previous);

        async Task<double> FunnelValueAsync(FunnelRequest req, DateTime from, DateTime to)
        {
            var result = await funnels.RunAsync(project, req with
            {
                DateFrom = from.ToString("o"),
                DateTo = to.ToString("o"),
                Breakdown = null,
                Sampling = 1,
                Explain = false,
            }, ct);
            var firstResult = result.Results.FirstOrDefault();
            if (firstResult is null || firstResult.Steps.Count == 0 || firstResult.Steps[0].Count == 0) return 0;
            return Math.Round(100.0 * firstResult.Steps[^1].Count / firstResult.Steps[0].Count, 4);
        }
    }

    static FunnelRequest ParseFunnel(JsonElement query)
    {
        if (!query.TryGetProperty("steps", out var stepsElement) || stepsElement.ValueKind != JsonValueKind.Array)
            throw new InsightGoneException(AlertErrors.FunnelInsightSteps);
        var steps = new List<FunnelStep>();
        foreach (var step in stepsElement.EnumerateArray())
        {
            if (step.ValueKind == JsonValueKind.String)
            {
                var raw = step.GetString()?.Trim();
                if (string.IsNullOrEmpty(raw)) continue;
                var action = raw.StartsWith("action:", StringComparison.Ordinal) ? raw[7..] : null;
                steps.Add(new FunnelStep(action ?? raw, null, action));
            }
            else if (step.ValueKind == JsonValueKind.Object)
            {
                var eventName = step.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString()! : "";
                var action = step.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
                var filters = step.TryGetProperty("filters", out var f) && f.ValueKind == JsonValueKind.Array
                    ? JsonSerializer.Deserialize(f.GetRawText(), AppJsonContext.Default.ListFilter)
                    : null;
                steps.Add(new FunnelStep(eventName, filters, action));
            }
        }
        if (steps.Count < 2) throw new InsightGoneException(AlertErrors.FunnelInsightNeedsLeastTwoSteps);
        var window = query.TryGetProperty("window_seconds", out var w) && w.TryGetInt64(out var seconds) ? seconds : (long?)null;
        var queryFilters = query.TryGetProperty("filters", out var qf) && qf.ValueKind == JsonValueKind.Array
            ? JsonSerializer.Deserialize(qf.GetRawText(), AppJsonContext.Default.ListFilter)
            : null;
        var from = query.TryGetProperty("date_from", out var df) && df.ValueKind == JsonValueKind.String ? df.GetString() : null;
        var to = query.TryGetProperty("date_to", out var dt) && dt.ValueKind == JsonValueKind.String ? dt.GetString() : null;
        return new FunnelRequest(steps, from, to, window, queryFilters, null, 1, false);
    }

    async Task<(double Value, double? Previous)> MeasureWebAsync(AlertRepository.AlertRecord alert, InsightRow insight, ProjectContext project, DateTime now,
        CancellationToken ct)
    {
        var saved = insight.Query.Deserialize(AppJsonContext.Default.WebInsightQuery) ?? throw new InsightGoneException(AlertErrors.InsightQuery);
        var span = AlertRules.Span(alert.WindowUnit);
        var result = await web.RunAsync(project, new WebAnalyticsRequest((now - span).ToString("o"), now.ToString("o"),
            alert.WindowUnit == "week" ? "day" : "hour", saved.Filters, null, false), ct);
        var metric = WebAlertMetrics.Normalize(alert.Metric);
        var previous = AlertRules.ComparesPeriods(alert.Condition) ? WebAlertMetrics.Value(metric, result.Previous) : (double?)null;
        return (WebAlertMetrics.Value(metric, result.Current), previous);
    }

    async Task<double> MeasureRfmAsync(AlertRepository.AlertRecord alert, InsightRow insight, ProjectContext project, CancellationToken ct)
    {
        var saved = insight.Query.Deserialize(AppJsonContext.Default.RfmRequest) ?? throw new InsightGoneException(AlertErrors.InsightQuery);
        var result = await rfm.RunAsync(project, saved with { Explain = false }, ct);
        var parts = (alert.Metric ?? "rfm_persons:champions").Split(':', 2);
        var segment = result.Segments.FirstOrDefault(s => s.Key == parts[1])
            ?? throw new InsightGoneException(AlertErrors.RfmReportSegment(parts[1]));
        return parts[0] == "rfm_revenue" ? segment.Revenue : segment.Persons;
    }

    async Task<(string Name, InsightRow Insight, string Metric, string Condition, double Threshold, string Window, AlertTarget Target,
        List<RootCauseDimension> Dimensions)> ValidateAsync(ProjectContext project, AlertBody req, CancellationToken ct)
    {
        var name = Ensure.NotBlank(req.Name, "name");
        Ensure.That(req.InsightId is > 0, AlertErrors.InsightIdRequired);
        var insight = await insights.GetAsync(project.ProjectId, req.InsightId!.Value, ct);
        Ensure.That(insight is not null, AlertErrors.UnknownInsight(req.InsightId));
        var dimensions = AlertRules.NormalizeRootCauseDimensions(req.RootCauseDimensions);
        var condition = req.Condition ?? AlertRules.Above;
        var threshold = req.Threshold ?? 0;
        AlertRules.Validate(condition, threshold);
        var window = Ensure.OneOf(req.Window ?? "day", "window", AlertRules.Windows);

        string metric;
        switch (insight!.Kind)
        {
            case "trends":
                Ensure.That(string.IsNullOrWhiteSpace(req.Metric) || req.Metric == "trend", AlertErrors.TrendAlertWatchesTrendValue);
                metric = "trend";
                break;
            case "funnels":
                Ensure.That(string.IsNullOrWhiteSpace(req.Metric) || req.Metric == "funnel_conversion",
                    AlertErrors.FunnelAlertMeasuresOverallConversion);
                metric = "funnel_conversion";
                break;
            case "rfm":
                metric = Ensure.NotBlank(req.Metric, "metric");
                var parts = metric.Split(':', 2);
                Ensure.That(parts.Length == 2 && parts[0] is "rfm_persons" or "rfm_revenue",
                    AlertErrors.MetricMustRfmPersonsSegmentRfm);
                Ensure.That(RfmSegments.Keys.Contains(parts[1]), AlertErrors.UnknownRfmSegment(parts[1]));
                Ensure.That(condition is AlertRules.Above or AlertRules.Below, AlertErrors.RfmAlertsSupportAboveBelowConditions);
                window = "day";
                break;
            case "web":
                metric = WebAlertMetrics.Normalize(req.Metric);
                break;
            default:
                throw new ValidationException(AlertErrors.AlertsWatchSavedTrendFunnelRfm);
        }

        var channel = Ensure.OneOf(req.Channel ?? AlertChannels.Webhook, "channel", AlertChannels.All);
        if (channel == AlertChannels.Email)
        {
            Ensure.That(email.Configured, AlertErrors.EmailAlertsNeedSmtpServerAlerts);
            return (name, insight, metric, condition, threshold, window, new AlertTarget(channel, null, EmailSender.ParseRecipients(req.EmailTo)), dimensions);
        }
        var url = WebhookSender.ParseUrl(req.WebhookUrl);
        await webhooks.CheckDestinationAsync(url, ct);
        return (name, insight, metric, condition, threshold, window, new AlertTarget(channel, url.ToString(), null), dimensions);
    }
}

public sealed class InsightGoneException(ApiError error) : ApiException(error);
