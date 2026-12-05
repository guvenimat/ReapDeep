using Dapper;
using Npgsql;

namespace ReapDeep.PersonWorker.Destinations;

public sealed class DestinationRepository(NpgsqlDataSource db)
{
    public sealed record DestinationRecord(
        long Id,
        long ProjectId,
        string Name,
        string Type,
        string Status,
        string ConfigJson,
        string? SecretCiphertext,
        string[]? EventNames,
        DateTime? FailingSince,
        string? LastError,
        DateTime? TestRequestedAt,
        string? LastTestResult,
        DateTime? LastTestAt,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        DateTime? PersonsSyncedAt = null);

    public sealed record ExportClaim(long DestinationId, DateTime Day, int Attempts, bool Manual);

    const string Select = """
        SELECT id, project_id, name, type, status, config::text AS config_json, secret_ciphertext,
               event_names, failing_since, last_error, test_requested_at, last_test_result, last_test_at, created_at, updated_at,
               persons_synced_at
        FROM destinations
        """;

    public async Task<List<DestinationRecord>> ListForSupervisorAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<DestinationRecord>(Select + " ORDER BY created_at, id", null)).AsList();
    }

    public async Task<List<DestinationRecord>> ListActiveBatchAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<DestinationRecord>(Select + " WHERE type IN ('s3', 'clickhouse', 'bigquery') AND status = 'active' ORDER BY id", null)).AsList();
    }

    public async Task<DestinationRecord?> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<DestinationRecord>(Select + " WHERE id = @Id", new { Id = id });
    }

    public async Task<bool> IsActiveAsync(long id, long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM destinations WHERE id = @Id AND project_id = @ProjectId AND status = 'active')",
            new { Id = id, ProjectId = projectId });
    }

    public async Task RecordDeliveredAsync(long id, int count, DateTime deliveredAt, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            UPDATE destinations
            SET status = 'active', last_error = NULL, last_error_at = NULL, failing_since = NULL,
                last_delivered_at = @DeliveredAt, delivered_events = delivered_events + @Count
            WHERE id = @Id AND status = 'active'
            """, new { Id = id, Count = count, DeliveredAt = deliveredAt });
    }

    public async Task<List<long>> ClaimTestsAsync(int limit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<long>("""
            WITH due AS (
                SELECT id FROM destinations
                WHERE test_requested_at IS NOT NULL AND type = 'kafka'
                ORDER BY test_requested_at
                LIMIT @Limit
                FOR UPDATE SKIP LOCKED
            )
            UPDATE destinations d SET test_requested_at = NULL
            FROM due WHERE d.id = due.id
            RETURNING d.id
            """, new { Limit = limit })).AsList();
    }

    public async Task CompleteTestAsync(long id, string result, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            UPDATE destinations SET last_test_result = @Result, last_test_at = @Now
            WHERE id = @Id
            """, new { Id = id, Result = result, Now = now });
    }

    public async Task SetFailingAsync(long id, string error, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            UPDATE destinations
            SET status = 'failing', last_error = @Error, last_error_at = @Now,
                failing_since = COALESCE(failing_since, @Now)
            WHERE id = @Id AND status = 'active'
            """, new { Id = id, Error = error, Now = now });
    }

    public async Task RecordTransientAsync(long id, string error, DateTime firstFailure, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            UPDATE destinations
            SET last_error = @Error, last_error_at = @Now,
                failing_since = COALESCE(failing_since, @FirstFailure)
            WHERE id = @Id AND status = 'active'
            """, new { Id = id, Error = error, FirstFailure = firstFailure, Now = now });
    }

    public async Task PlanExportAsync(long destinationId, DateTime day, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            INSERT INTO destination_exports (destination_id, day, status, manual)
            VALUES (@DestinationId, @Day::date, 'pending', false)
            ON CONFLICT (destination_id, day) DO NOTHING
            """, new { DestinationId = destinationId, Day = day });
    }

    public async Task<List<ExportClaim>> ClaimExportsAsync(int limit, DateTime leaseUntil, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<ExportClaim>("""
            WITH due AS (
                SELECT e.destination_id, e.day
                FROM destination_exports e
                JOIN destinations d ON d.id = e.destination_id
                WHERE d.status = 'active' AND d.type IN ('s3', 'clickhouse', 'bigquery')
                  AND (
                    (e.status = 'pending' AND (e.next_attempt_at IS NULL OR e.next_attempt_at <= now()))
                    OR (e.status = 'failed' AND e.next_attempt_at IS NOT NULL AND e.next_attempt_at <= now())
                    OR (e.status = 'running' AND e.lease_until IS NOT NULL AND e.lease_until < now())
                  )
                ORDER BY e.day, e.destination_id
                LIMIT @Limit
                FOR UPDATE SKIP LOCKED
            )
            UPDATE destination_exports e
            SET status = 'running', attempts = e.attempts + 1, started_at = now(),
                lease_until = @LeaseUntil, error = NULL, finished_at = NULL
            FROM due
            WHERE e.destination_id = due.destination_id AND e.day = due.day
            RETURNING e.destination_id, e.day, e.attempts, e.manual
            """, new { Limit = limit, LeaseUntil = leaseUntil })).AsList();
    }

    public async Task MarkPersonsSyncedAsync(long id, DateTime now, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("UPDATE destinations SET persons_synced_at = @Now WHERE id = @Id", new { Id = id, Now = now });
    }

    public async Task RecordExportSucceededAsync(long id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            UPDATE destinations
            SET failing_since = NULL, last_error = NULL, last_error_at = NULL
            WHERE id = @Id AND status = 'active'
            """, new { Id = id });
    }

    public async Task MarkExportDoneAsync(long destinationId, DateTime day, long rows, long bytes, string objectKey, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            UPDATE destination_exports
            SET status = 'done', rows = @Rows, bytes = @Bytes, object_key = @ObjectKey,
                error = NULL, finished_at = now(), lease_until = NULL, next_attempt_at = NULL
            WHERE destination_id = @DestinationId AND day = @Day::date
            """, new { DestinationId = destinationId, Day = DateTime.SpecifyKind(day, DateTimeKind.Utc), Rows = rows, Bytes = bytes, ObjectKey = objectKey });
    }

    public async Task MarkExportFailedAsync(long destinationId, DateTime day, string error, DateTime? nextAttemptAt, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            UPDATE destination_exports
            SET status = 'failed', error = @Error, finished_at = now(), lease_until = NULL,
                next_attempt_at = @NextAttemptAt
            WHERE destination_id = @DestinationId AND day = @Day::date
            """, new { DestinationId = destinationId, Day = DateTime.SpecifyKind(day, DateTimeKind.Utc), Error = error, NextAttemptAt = nextAttemptAt });
    }
}
