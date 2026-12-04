using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Npgsql;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Alerts;
using ReapDeep.QueryApi.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Catalog;
using ReapDeep.QueryApi.Experiments;
using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.QueryApi.Metadata;

namespace ReapDeep.QueryApi.Ai;

public sealed class DigestRepository(NpgsqlDataSource db)
{
    public const int KeptNotes = 50;

    public sealed record NoteRecord(long Id, string Trigger, string PeriodFrom, string PeriodTo, string EmailedTo, DateTime CreatedAt, string Answer);
    public sealed record ScheduleRecord(long ProjectId, string Frequency, int Weekday, int MonthDay, int Hour, string EmailTo, DateTime NextRunAt,
        DateTime? LastRunAt, string? LastError, string Timezone, string ProjectName, int FailedAttempts);

    public async Task<long> SaveNoteAsync(long projectId, string origin, string from, string to, AiAnswer answer, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(answer, AppJsonContext.Default.AiAnswer);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO ai_notes (project_id, trigger, period_from, period_to, answer) VALUES ($1, $2, $3::date, $4::date, $5::jsonb) RETURNING id;
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = projectId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = origin });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = from });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = to });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = json });
        var id = (long)(await cmd.ExecuteScalarAsync(ct))!;
        await conn.ExecuteAsync("""
            DELETE FROM ai_notes WHERE project_id = @ProjectId AND id NOT IN (SELECT id FROM ai_notes WHERE project_id = @ProjectId ORDER BY created_at DESC LIMIT @Keep)
            """, new { ProjectId = projectId, Keep = KeptNotes });
        return id;
    }

    public async Task MarkEmailedAsync(long noteId, string[] to, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("UPDATE ai_notes SET emailed_to = @To WHERE id = @Id", new { Id = noteId, To = to });
    }

    public async Task<List<AiNote>> ListNotesAsync(long projectId, int limit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<NoteRecord>("""
            SELECT id, "trigger", period_from::text AS period_from, period_to::text AS period_to, array_to_string(emailed_to, ',') AS emailed_to, created_at,
                   answer::text AS answer
            FROM ai_notes WHERE project_id = @ProjectId ORDER BY created_at DESC LIMIT @Limit
            """, new { ProjectId = projectId, Limit = limit });
        return [.. rows.Select(r => new AiNote(r.Id, r.Trigger, r.PeriodFrom, r.PeriodTo, Split(r.EmailedTo), r.CreatedAt,
            JsonSerializer.Deserialize(r.Answer, AppJsonContext.Default.AiAnswer)!))];
    }

    const string ScheduleSelect = """
        SELECT s.project_id, s.frequency, s.weekday::int AS weekday, s.month_day::int AS month_day, s.hour::int AS hour, array_to_string(s.email_to, ',') AS email_to, s.next_run_at, s.last_run_at,
               s.last_error, p.timezone, p.name AS project_name, s.failed_attempts
        FROM ai_digest_schedules s JOIN projects p ON p.id = s.project_id
        """;

    public async Task<ScheduleRecord?> GetScheduleAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<ScheduleRecord>(ScheduleSelect + " WHERE s.project_id = @ProjectId", new { ProjectId = projectId });
    }

    public async Task SaveScheduleAsync(long projectId, string frequency, int weekday, int monthDay, int hour, string[] emailTo, DateTime nextRunAt, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            INSERT INTO ai_digest_schedules (project_id, frequency, weekday, month_day, hour, email_to, next_run_at)
            VALUES (@ProjectId, @Frequency, @Weekday::smallint, @MonthDay::smallint, @Hour::smallint, @EmailTo, @NextRunAt)
            ON CONFLICT (project_id) DO UPDATE SET frequency = EXCLUDED.frequency, weekday = EXCLUDED.weekday, month_day = EXCLUDED.month_day,
                hour = EXCLUDED.hour, email_to = EXCLUDED.email_to, next_run_at = EXCLUDED.next_run_at, last_error = NULL, updated_at = now()
            """, new { ProjectId = projectId, Frequency = frequency, Weekday = weekday, MonthDay = monthDay, Hour = hour, EmailTo = emailTo, NextRunAt = nextRunAt });
    }

    public async Task DeleteScheduleAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("DELETE FROM ai_digest_schedules WHERE project_id = @ProjectId", new { ProjectId = projectId });
    }

    public async Task<List<ScheduleRecord>> ClaimDueAsync(int limit, DateTime leaseUntil, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var ids = (await conn.QueryAsync<long>("""
            UPDATE ai_digest_schedules SET next_run_at = @LeaseUntil
            WHERE project_id IN (SELECT project_id FROM ai_digest_schedules WHERE next_run_at <= now() ORDER BY next_run_at LIMIT @Limit FOR UPDATE SKIP LOCKED)
            RETURNING project_id
            """, new { Limit = limit, LeaseUntil = leaseUntil })).ToArray();
        if (ids.Length == 0) return [];
        return (await conn.QueryAsync<ScheduleRecord>(ScheduleSelect + " WHERE s.project_id = ANY(@Ids)", new { Ids = ids })).AsList();
    }

    public async Task FinishRunAsync(long projectId, DateTime nextRunAt, string? error, int failedAttempts, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            UPDATE ai_digest_schedules SET next_run_at = @NextRunAt, last_run_at = now(), last_error = @Error, failed_attempts = @FailedAttempts
            WHERE project_id = @ProjectId
            """, new { ProjectId = projectId, NextRunAt = nextRunAt, Error = error, FailedAttempts = failedAttempts });
    }

    public static List<string> Split(string text) => [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
