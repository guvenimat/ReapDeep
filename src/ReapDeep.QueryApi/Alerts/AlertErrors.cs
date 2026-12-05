using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Alerts;

public static class AlertErrors
{
    public static readonly ApiError AlertNotFound = new("alert.not_found", "Alert not found");

    public static readonly ApiError ThresholdMustNumber = new("alert.threshold_must_number", "threshold must be a number");

    public static readonly ApiError ThresholdChangeConditionPercentageBetween = new("alert.threshold_change_condition_percentage_between", "threshold of a change condition is a percentage between 0 and 10000");

    public static ApiError TooManyAlerts(object? maxAlertsPerProject) =>
        new("alert.too_many_alerts", $"A project can have at most {maxAlertsPerProject} alerts");

    public static readonly ApiError EmailAlertsNeedSmtpServerAlerts = new("alert.email_alerts_need_smtp_server_alerts", "Email alerts need an SMTP server (Alerts__Smtp__Host)");

    public static readonly ApiError InsightIdRequired = new("alert.insight_id_required", "insight_id is required");

    public static ApiError UnknownInsight(object? insightId) =>
        new("alert.unknown_insight", $"Unknown insight: {insightId}");

    public static readonly ApiError TrendAlertWatchesTrendValue = new("alert.trend_alert_watches_trend_value", "A trend alert watches the trend value");

    public static readonly ApiError FunnelAlertMeasuresOverallConversion = new("alert.funnel_alert_measures_overall_conversion", "A funnel alert measures overall conversion");

    public static readonly ApiError MetricMustRfmPersonsSegmentRfm = new("alert.metric_must_rfm_persons_segment_rfm", "metric must be rfm_persons:<segment> or rfm_revenue:<segment>");

    public static ApiError UnknownRfmSegment(object? value) =>
        new("alert.unknown_rfm_segment", $"Unknown RFM segment: {value}");

    public static readonly ApiError RfmAlertsSupportAboveBelowConditions = new("alert.rfm_alerts_support_above_below_conditions", "RFM alerts support above and below conditions");

    public static readonly ApiError AlertsWatchSavedTrendFunnelRfm = new("alert.alerts_watch_saved_trend_funnel_rfm",
        "Alerts watch a saved trend, funnel, RFM or web analytics insight");

    public static ApiError UnknownWebMetric(object? metric) =>
        new("alert.unknown_web_metric", $"Unknown web metric: {metric}");

    public static readonly ApiError InsightMissing = new("alert.insight_missing", "The insight is missing");

    public static readonly ApiError InsightTrendFunnelRfmAnalysis = new("alert.insight_trend_funnel_rfm_analysis",
        "The insight is not a trend, funnel, RFM or web analytics analysis");

    public static readonly ApiError InsightQuery = new("alert.insight_query", "The insight has no query");

    public static readonly ApiError InsightReturnedSeries = new("alert.insight_returned_series", "The insight returned no series");

    public static readonly ApiError FunnelInsightSteps = new("alert.funnel_insight_steps", "The funnel insight has no steps");

    public static readonly ApiError FunnelInsightNeedsLeastTwoSteps = new("alert.funnel_insight_needs_least_two_steps", "The funnel insight needs at least two steps");

    public static ApiError RfmReportSegment(object? value) =>
        new("alert.rfm_report_segment", $"The RFM report has no segment '{value}'");

    public static ApiError EmailNeedsAddresses(object? maxRecipients) =>
        new("alert.email_needs_addresses", $"email_to needs 1-{maxRecipients} addresses");

    public static ApiError InvalidEmailAddress(object? e) =>
        new("alert.invalid_email_address", $"Invalid email address: '{e}'");

    public static readonly ApiError WebhookUrlMustHttpHttpsUrl = new("alert.webhook_url_must_http_https_url", "webhook_url must be an http or https URL without credentials");

    public static ApiError WebhookUrlHostDoesResolve(object? host) =>
        new("alert.webhook_url_host_does_resolve", $"webhook_url: host '{host}' does not resolve");

    public static ApiError WebhookUrlHostDoesResolve2(object? host) =>
        new("alert.webhook_url_host_does_resolve", $"webhook_url: host '{host}' does not resolve");

    public static ApiError WebhookUrlResolvesPrivateLocalAddress(object? host, object? blocked) =>
        new("alert.webhook_url_resolves_private_local_address", $"webhook_url: {host} resolves to a private or local address ({blocked}); set Alerts__AllowPrivateWebhooks to allow it");

    public static ApiError TooManyRootCauseDimensions(object? maxDimensions) =>
        new("alert.too_many_root_cause_dimensions", $"An alert can have at most {maxDimensions} extra root cause dimensions");

    public static ApiError RootCauseDimensionProperty(object? property) =>
        new("alert.root_cause_dimension_property", $"Invalid root cause dimension property: '{property}'");

    public static readonly ApiError RootCauseDimensionScope = new("alert.root_cause_dimension_scope", "A root cause dimension scope must be event or person");

    public static readonly ApiError RootCauseNotFound = new("alert_root_cause.not_found", "Root cause not found for this alert event");

    public static ApiError RootCauseNotReady(object? status) =>
        new("alert_root_cause.not_ready", $"The root cause is not ready; its status is '{status}'");

    public static readonly ApiError EventNotFound = new("alert_event.not_found", "Alert event not found");

    public static readonly ApiError RetryPending = new("alert.retry_pending", "This delivery is still being retried automatically");

    public static readonly ApiError AlreadyDelivered = new("alert.already_delivered", "This delivery already succeeded");

    public static readonly ApiError NothingToResend = new("alert.nothing_to_resend", "This event has no notification to resend");
}
