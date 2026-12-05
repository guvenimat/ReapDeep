using ReapDeep.Analytics.RootCause;

namespace ReapDeep.QueryApi.Alerts;

public sealed record RootCauseDimension(string Scope, string Property);

public sealed record AlertBody(string? Name, long? InsightId, string? Condition, double? Threshold, string? Window, string? WebhookUrl, bool? Enabled,
    string? Channel = null, List<string>? EmailTo = null, string? Metric = null, List<RootCauseDimension>? RootCauseDimensions = null);

public sealed record AlertRow(
    long Id, string Name, long InsightId, string InsightName, string? Metric, string Condition, double Threshold, string Window, string Channel,
    string? WebhookUrl, string[]? EmailTo, string? Secret, bool Enabled, string State, double? LastValue, double? PreviousValue, string? LastError,
    DateTime? LastCheckedAt, DateTime NextCheckAt, string? CreatedBy, DateTime CreatedAt, List<RootCauseDimension>? RootCauseDimensions = null);

public sealed record AlertsResponse(List<AlertRow> Alerts);

public sealed record AlertEventRow(long Id, string Kind, double? Value, double? PreviousValue, string Message, int? ResponseStatus, string? DeliveryError,
    string DeliveryStatus, int Attempts, DateTime? NextAttemptAt, DateTime? DeliveredAt, DateTime CreatedAt, string? RootCauseStatus = null);

public sealed record RootCauseResponse(string Status, RootCauseResult? Result, string? Error, DateTime CreatedAt);

public sealed record AlertEventsResponse(List<AlertEventRow> Events);

public sealed record AlertCheckResponse(string State, double? Value, double? PreviousValue, string Message, AlertEventRow? Event);

public sealed record AlertTestRequest(long? AlertId, string? Name, string? Channel, string? WebhookUrl, List<string>? EmailTo);

public sealed record AlertTestResponse(bool Delivered, int? ResponseStatus, string? Error);

public sealed record AlertWebhookInsight(long Id, string Name);

public sealed record SlackMessage(string Text);

public sealed record EmailMessage(string Subject, string Text);

public sealed record AlertWebhookPayload(
    long AlertId, string AlertName, long ProjectId, string State, string Condition, double Threshold, string Window,
    double Value, double? PreviousValue, string Message, AlertWebhookInsight Insight, DateTime CheckedAt);
