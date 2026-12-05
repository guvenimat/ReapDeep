using System.Text.Json;
using Dapper;
using Npgsql;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Alerts;

public sealed class AlertRepository(NpgsqlDataSource db)
{
    internal sealed record AlertRecord(
        long Id, long ProjectId, string TimeZone, string Name, long InsightId, string InsightName, string? Metric, string Condition, double Threshold,
        string WindowUnit, string Channel, string? WebhookUrl, string[]? EmailTo, string Secret, bool Enabled, string State, double? LastValue, double? PreviousValue,
        string? LastError, DateTime? LastCheckedAt, DateTime NextCheckAt, string? CreatedBy, DateTime CreatedAt, string RootCauseDimensions)
    {
        public AlertRow ToContract(bool withSecret) => new(Id, Name, InsightId, InsightName, Metric, Condition, Threshold, WindowUnit, Channel, WebhookUrl,
            EmailTo, withSecret && Channel == AlertChannels.Webhook ? Secret : null, Enabled, State, LastValue, PreviousValue, LastError,
            LastCheckedAt, NextCheckAt, CreatedBy, CreatedAt, DimensionList());

        public List<RootCauseDimension> DimensionList() =>
            JsonSerializer.Deserialize(RootCauseDimensions, AppJsonContext.Default.ListRootCauseDimension) ?? [];
    }

    internal sealed record AlertEventRecord(long Id, string Kind, double? Value, double? PreviousValue, string Message, int? ResponseStatus,
        string? DeliveryError, string DeliveryStatus, int Attempts, DateTime? NextAttemptAt, DateTime? DeliveredAt, DateTime CreatedAt)
    {
        public AlertEventRow ToContract() => new(Id, Kind, Value, PreviousValue, Message, ResponseStatus, DeliveryError, DeliveryStatus, Attempts,
            NextAttemptAt, DeliveredAt, CreatedAt);
    }

    internal sealed record AlertEventHistoryRecord(long Id, string Kind, double? Value, double? PreviousValue, string Message, int? ResponseStatus,
        string? DeliveryError, string DeliveryStatus, int Attempts, DateTime? NextAttemptAt, DateTime? DeliveredAt, DateTime CreatedAt, string? RootCauseStatus)
    {
        public AlertEventRow ToContract() => new(Id, Kind, Value, PreviousValue, Message, ResponseStatus, DeliveryError, DeliveryStatus, Attempts,
            NextAttemptAt, DeliveredAt, CreatedAt, RootCauseStatus);
    }

    internal sealed record DeliveryRecord(long EventId, long AlertId, string Channel, string? WebhookUrl, string[]? EmailTo, string Secret, string Payload,
        int Attempts);

    const string EventColumns =
        "id, kind, value, previous_value, message, response_status, delivery_error, delivery_status, attempts, next_attempt_at, delivered_at, created_at";

    const string Select = """
        SELECT a.id, a.project_id, p.timezone AS time_zone, a.name, a.insight_id, i.name AS insight_name, a.metric, a.condition, a.threshold,
               a.window_unit, a.channel, a.webhook_url, a.email_to, a.secret, a.enabled, a.state, a.last_value, a.previous_value, a.last_error,
               a.last_checked_at, a.next_check_at, u.email AS created_by, a.created_at, a.root_cause_dimensions::text AS root_cause_dimensions
        FROM alerts a
        JOIN projects p ON p.id = a.project_id
        JOIN insights i ON i.id = a.insight_id
        LEFT JOIN users u ON u.id = a.created_by
        """;

    internal async Task<List<AlertRecord>> ListAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<AlertRecord>(Select + " WHERE a.project_id = @ProjectId ORDER BY a.created_at DESC", new { ProjectId = projectId })).AsList();
    }

    internal async Task<AlertRecord?> GetAsync(long projectId, long id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<AlertRecord>(Select + " WHERE a.project_id = @ProjectId AND a.id = @Id", new { ProjectId = projectId, Id = id });
    }

    public async Task<long> CreateAsync(long projectId, string name, long insightId, string? metric, string condition, double threshold, string window,
        AlertTarget target, string secret, bool enabled, long createdBy, string rootCauseDimensions, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<long>("""
            INSERT INTO alerts (project_id, name, insight_id, metric, condition, threshold, window_unit, channel, webhook_url, email_to, secret, enabled, created_by, root_cause_dimensions)
            VALUES (@ProjectId, @Name, @InsightId, @Metric, @Condition, @Threshold, @Window, @Channel, @WebhookUrl, @EmailTo, @Secret, @Enabled, @CreatedBy, @RootCauseDimensions::jsonb) RETURNING id
            """, new { ProjectId = projectId, Name = name, InsightId = insightId, Metric = metric, Condition = condition, Threshold = threshold,
            Window = window, target.Channel, target.WebhookUrl, target.EmailTo, Secret = secret, Enabled = enabled, CreatedBy = createdBy,
            RootCauseDimensions = rootCauseDimensions });
    }

    public async Task<bool> UpdateAsync(long projectId, long id, string name, long insightId, string? metric, string condition, double threshold,
        string window, AlertTarget target, bool enabled, bool rulesChanged, string rootCauseDimensions, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync("""
            UPDATE alerts SET name = @Name, insight_id = @InsightId, metric = @Metric, condition = @Condition, threshold = @Threshold, window_unit = @Window,
                   channel = @Channel, webhook_url = @WebhookUrl, email_to = @EmailTo, enabled = @Enabled, updated_at = now(),
                   root_cause_dimensions = @RootCauseDimensions::jsonb,
                   next_check_at = CASE WHEN @RulesChanged THEN now() ELSE next_check_at END
            WHERE id = @Id AND project_id = @ProjectId
            """, new { Name = name, InsightId = insightId, Metric = metric, Condition = condition, Threshold = threshold, Window = window,
            target.Channel, target.WebhookUrl, target.EmailTo, Enabled = enabled, RulesChanged = rulesChanged, RootCauseDimensions = rootCauseDimensions,
            Id = id, ProjectId = projectId }) > 0;
    }

    public async Task<bool> DeleteAsync(long projectId, long id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync("DELETE FROM alerts WHERE id = @Id AND project_id = @ProjectId", new { Id = id, ProjectId = projectId }) > 0;
    }

    public async Task<List<AlertEventRow>> EventsAsync(long projectId, long id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<AlertEventHistoryRecord>("""
            SELECT e.id, e.kind, e.value, e.previous_value, e.message, e.response_status, e.delivery_error, e.delivery_status,
                   e.attempts, e.next_attempt_at, e.delivered_at, e.created_at, rc.status AS root_cause_status
            FROM alert_events e
            LEFT JOIN alert_root_causes rc ON rc.alert_event_id = e.id AND rc.project_id = e.project_id
            WHERE e.alert_id = @Id AND e.project_id = @ProjectId
            ORDER BY e.created_at DESC, e.id DESC LIMIT 50
            """, new { Id = id, ProjectId = projectId });
        return rows.Select(r => r.ToContract()).ToList();
    }

    internal async Task<List<AlertRecord>> ClaimDueAsync(int limit, DateTime leaseUntil, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var ids = (await conn.QueryAsync<long>("""
            UPDATE alerts SET next_check_at = @LeaseUntil
            WHERE id IN (SELECT id FROM alerts WHERE enabled AND next_check_at <= now() ORDER BY next_check_at LIMIT @Limit FOR UPDATE SKIP LOCKED)
            RETURNING id
            """, new { Limit = limit, LeaseUntil = leaseUntil })).ToArray();
        if (ids.Length == 0) return [];
        return (await conn.QueryAsync<AlertRecord>(Select + " WHERE a.id = ANY(@Ids)", new { Ids = ids })).AsList();
    }

    public async Task SaveResultAsync(long id, string state, double? value, double? previous, string? error, DateTime nextCheckAt, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            UPDATE alerts SET state = @State, last_value = @Value, previous_value = @Previous, last_error = @Error,
                   last_checked_at = now(), next_check_at = @NextCheckAt
            WHERE id = @Id
            """, new { State = state, Value = value, Previous = previous, Error = error, NextCheckAt = nextCheckAt, Id = id });
    }

    public async Task<AlertEventRow> AddEventAsync(long alertId, long projectId, string kind, double? value, double? previous, string message,
        string? payload, DateTime? sendUntil, CancellationToken ct, string channel = AlertChannels.Webhook)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var row = await conn.QuerySingleAsync<AlertEventRecord>($"""
            INSERT INTO alert_events (alert_id, project_id, kind, value, previous_value, message, payload, delivery_status, next_attempt_at, channel)
            VALUES (@AlertId, @ProjectId, @Kind, @Value, @Previous, @Message, @Payload, @Status, @SendUntil, @Channel)
            RETURNING {EventColumns}
            """, new { AlertId = alertId, ProjectId = projectId, Kind = kind, Value = value, Previous = previous, Message = message,
            Payload = payload, Status = payload is null ? AlertRules.DeliveryNone : AlertRules.DeliveryPending, SendUntil = sendUntil, Channel = channel });
        return row.ToContract();
    }

    public async Task<AlertEventRow> RecordAttemptAsync(long eventId, int? responseStatus, string? deliveryError, string deliveryStatus,
        DateTime? nextAttemptAt, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var row = await conn.QuerySingleAsync<AlertEventRecord>($"""
            UPDATE alert_events SET attempts = attempts + 1, response_status = @ResponseStatus, delivery_error = @DeliveryError,
                   delivery_status = @DeliveryStatus, next_attempt_at = @NextAttemptAt,
                   delivered_at = CASE WHEN @DeliveryStatus = 'delivered' THEN now() ELSE delivered_at END
            WHERE id = @Id
            RETURNING {EventColumns}
            """, new { Id = eventId, ResponseStatus = responseStatus, DeliveryError = deliveryError, DeliveryStatus = deliveryStatus,
            NextAttemptAt = nextAttemptAt });
        return row.ToContract();
    }

    internal async Task<DeliveryRecord?> ClaimFailedAsync(long projectId, long alertId, long eventId, DateTime leaseUntil, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<DeliveryRecord>("""
            UPDATE alert_events e SET delivery_status = 'pending', next_attempt_at = @LeaseUntil
            FROM alerts a
            WHERE e.id = @EventId AND e.alert_id = @AlertId AND e.project_id = @ProjectId AND e.delivery_status = 'failed' AND a.id = e.alert_id
            RETURNING e.id AS event_id, e.alert_id, e.channel, a.webhook_url, a.email_to, a.secret, e.payload, e.attempts
            """, new { ProjectId = projectId, AlertId = alertId, EventId = eventId, LeaseUntil = leaseUntil });
    }

    public async Task<string?> DeliveryStatusAsync(long projectId, long alertId, long eventId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<string?>(
            "SELECT delivery_status FROM alert_events WHERE id = @EventId AND alert_id = @AlertId AND project_id = @ProjectId",
            new { ProjectId = projectId, AlertId = alertId, EventId = eventId });
    }

    internal async Task<List<DeliveryRecord>> ClaimRetriesAsync(int limit, DateTime leaseUntil, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<DeliveryRecord>("""
            WITH due AS (
                SELECT id FROM alert_events
                WHERE delivery_status = 'pending' AND next_attempt_at <= now()
                ORDER BY next_attempt_at LIMIT @Limit FOR UPDATE SKIP LOCKED
            )
            UPDATE alert_events e SET next_attempt_at = @LeaseUntil
            FROM due, alerts a
            WHERE e.id = due.id AND a.id = e.alert_id
            RETURNING e.id AS event_id, e.alert_id, e.channel, a.webhook_url, a.email_to, a.secret, e.payload, e.attempts
            """, new { Limit = limit, LeaseUntil = leaseUntil });
        return rows.AsList();
    }
}
