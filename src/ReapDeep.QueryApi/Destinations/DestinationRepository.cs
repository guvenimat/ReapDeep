using Dapper;
using Npgsql;

namespace ReapDeep.QueryApi.Destinations;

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
        string? LastError,
        DateTime? LastErrorAt,
        DateTime? LastDeliveredAt,
        long DeliveredEvents,
        DateTime? FailingSince,
        string? LastTestResult,
        DateTime? LastTestAt,
        string? CreatedBy,
        DateTime CreatedAt,
        DateTime UpdatedAt);

    public sealed record DestinationExportRecord(
        long DestinationId,
        DateTime Day,
        string Status,
        long Rows,
        long Bytes,
        string? ObjectKey,
        int Attempts,
        string? Error,
        DateTime? StartedAt,
        DateTime? FinishedAt);

    const string Select = """
        SELECT d.id, d.project_id, d.name, d.type, d.status, d.config::text AS config_json,
               d.secret_ciphertext, d.event_names, d.last_error, d.last_error_at, d.last_delivered_at,
               d.delivered_events, d.failing_since, d.last_test_result, d.last_test_at, u.email AS created_by, d.created_at, d.updated_at
        FROM destinations d
        LEFT JOIN users u ON u.id = d.created_by
        """;

    public async Task<List<DestinationRecord>> ListAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<DestinationRecord>(Select + " WHERE d.project_id = @ProjectId ORDER BY d.created_at DESC",
            new { ProjectId = projectId })).AsList();
    }

    public async Task<DestinationRecord?> GetAsync(long projectId, long id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<DestinationRecord>(Select + " WHERE d.project_id = @ProjectId AND d.id = @Id",
            new { ProjectId = projectId, Id = id });
    }

    public async Task<long> CountAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<long>("SELECT count(*) FROM destinations WHERE project_id = @ProjectId", new { ProjectId = projectId });
    }

    public async Task<long> CreateAsync(long projectId, string name, string type, string status, string configJson, string? secretCiphertext,
        string[]? eventNames, long createdBy, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<long>("""
            INSERT INTO destinations (project_id, name, type, status, config, secret_ciphertext, event_names, created_by)
            VALUES (@ProjectId, @Name, @Type, @Status, @Config::jsonb, @SecretCiphertext, @EventNames, @CreatedBy)
            RETURNING id
            """, new { ProjectId = projectId, Name = name, Type = type, Status = status, Config = configJson, SecretCiphertext = secretCiphertext,
            EventNames = eventNames, CreatedBy = createdBy });
    }

    public async Task<bool> UpdateAsync(long projectId, long id, string name, string configJson, string? secretCiphertext, string[]? eventNames,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync("""
            UPDATE destinations
            SET name = @Name, config = @Config::jsonb, secret_ciphertext = @SecretCiphertext,
                event_names = @EventNames, updated_at = now()
            WHERE project_id = @ProjectId AND id = @Id
            """, new { ProjectId = projectId, Id = id, Name = name, Config = configJson, SecretCiphertext = secretCiphertext,
            EventNames = eventNames }) > 0;
    }

    public async Task<bool> DeleteAsync(long projectId, long id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync("DELETE FROM destinations WHERE project_id = @ProjectId AND id = @Id",
            new { ProjectId = projectId, Id = id }) > 0;
    }

    public async Task<bool> SetStatusAsync(long projectId, long id, string status, bool clearFailure, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync("""
            UPDATE destinations
            SET status = @Status,
                failing_since = CASE WHEN @ClearFailure THEN NULL ELSE failing_since END,
                last_error = CASE WHEN @ClearFailure THEN NULL ELSE last_error END,
                last_error_at = CASE WHEN @ClearFailure THEN NULL ELSE last_error_at END,
                updated_at = now()
            WHERE project_id = @ProjectId AND id = @Id
            """, new { ProjectId = projectId, Id = id, Status = status, ClearFailure = clearFailure }) > 0;
    }

    public async Task<bool> RequestTestAsync(long projectId, long id, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync("""
            UPDATE destinations SET test_requested_at = now()
            WHERE project_id = @ProjectId AND id = @Id AND type = 'kafka'
            """, new { ProjectId = projectId, Id = id }) > 0;
    }

    public async Task<bool> SetSecretAsync(long projectId, long id, string secretCiphertext, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync("""
            UPDATE destinations SET secret_ciphertext = @SecretCiphertext, updated_at = now()
            WHERE project_id = @ProjectId AND id = @Id
            """, new { ProjectId = projectId, Id = id, SecretCiphertext = secretCiphertext }) > 0;
    }

    public async Task<List<DestinationExportRecord>> ListExportsAsync(long projectId, long destinationId, int limit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<DestinationExportRecord>("""
            SELECT e.destination_id, e.day, e.status, e.rows, e.bytes, e.object_key, e.attempts, e.error, e.started_at, e.finished_at
            FROM destination_exports e
            JOIN destinations d ON d.id = e.destination_id
            WHERE e.destination_id = @DestinationId AND d.project_id = @ProjectId
            ORDER BY e.day DESC
            LIMIT @Limit
            """, new { ProjectId = projectId, DestinationId = destinationId, Limit = limit })).AsList();
    }

    public async Task<string?> EnqueueExportAsync(long projectId, long destinationId, DateTime day, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<string?>("""
            INSERT INTO destination_exports (destination_id, day, status, manual)
            SELECT d.id, @Day::date, 'pending', true
            FROM destinations d
            WHERE d.id = @DestinationId AND d.project_id = @ProjectId AND d.type IN ('s3', 'clickhouse', 'bigquery')
            ON CONFLICT (destination_id, day) DO UPDATE
            SET status = CASE WHEN destination_exports.status = 'running' THEN 'running' ELSE 'pending' END,
                error = CASE WHEN destination_exports.status = 'running' THEN destination_exports.error ELSE NULL END,
                finished_at = CASE WHEN destination_exports.status = 'running' THEN destination_exports.finished_at ELSE NULL END,
                next_attempt_at = CASE WHEN destination_exports.status = 'running' THEN destination_exports.next_attempt_at ELSE NULL END
            RETURNING status
            """, new { ProjectId = projectId, DestinationId = destinationId, Day = day });
    }
}
