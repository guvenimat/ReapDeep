using Dapper;
using Npgsql;
using NpgsqlTypes;
using AnalyticsDataRetention = ReapDeep.Analytics.DataRetention;

namespace ReapDeep.PersonWorker.DataRetention;

public sealed class DataRetentionRepository(NpgsqlDataSource db)
{
    public sealed record DueProjectRecord(long ProjectId, int RetentionDays);

    public async Task<List<DueProjectRecord>> DueProjectsAsync(int batchSize, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<DueProjectRecord>("""
            SELECT p.id AS project_id, p.retention_days
            FROM projects p
            LEFT JOIN project_retention_runs r ON r.project_id = p.id
            WHERE p.retention_days < @MaxDays
              AND (r.project_id IS NULL OR r.deleted_before < (now() AT TIME ZONE 'UTC')::date - p.retention_days)
            ORDER BY p.id
            LIMIT @BatchSize
            """, new { MaxDays = AnalyticsDataRetention.MaxDays, BatchSize = batchSize });
        return rows.AsList();
    }

    public async Task MarkSucceededAsync(long projectId, DateTime floor, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO project_retention_runs (project_id, deleted_before, ran_at, last_error)
            SELECT $1, $2, now(), NULL
            WHERE EXISTS (SELECT 1 FROM projects WHERE id = $1)
            ON CONFLICT (project_id) DO UPDATE
            SET deleted_before = EXCLUDED.deleted_before, ran_at = EXCLUDED.ran_at, last_error = NULL
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = projectId });
        cmd.Parameters.Add(new NpgsqlParameter<DateTime> { TypedValue = floor, NpgsqlDbType = NpgsqlDbType.Date });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task MarkFailedAsync(long projectId, string error, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO project_retention_runs (project_id, deleted_before, ran_at, last_error)
            SELECT $1, DATE '1970-01-01', now(), $2
            WHERE EXISTS (SELECT 1 FROM projects WHERE id = $1)
            ON CONFLICT (project_id) DO UPDATE
            SET ran_at = EXCLUDED.ran_at, last_error = EXCLUDED.last_error
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = projectId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = error });
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
