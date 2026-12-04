using Npgsql;

namespace ReapDeep.Ingestion.Capture;

public enum ClaimState { Claimed, Done, InProgress }

public sealed record ClaimResult(ClaimState State, CaptureResponse? Response = null);

public sealed class IdempotencyRepository(NpgsqlDataSource db)
{
    public async Task<ClaimResult> ClaimAsync(long projectId, string key, TimeSpan staleAfter, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using (var claim = new NpgsqlCommand("""
            INSERT INTO ingest_requests (project_id, key, status) VALUES ($1, $2, 'pending')
            ON CONFLICT (project_id, key) DO UPDATE SET status = 'pending', created_at = now(), completed_at = NULL
            WHERE ingest_requests.status = 'pending' AND ingest_requests.created_at < now() - make_interval(secs => $3)
            RETURNING 1
            """, conn))
        {
            claim.Parameters.Add(new NpgsqlParameter<long> { TypedValue = projectId });
            claim.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key });
            claim.Parameters.Add(new NpgsqlParameter<double> { TypedValue = staleAfter.TotalSeconds });
            if (await claim.ExecuteScalarAsync(ct) is not null) return new ClaimResult(ClaimState.Claimed);
        }
        await using var read = new NpgsqlCommand("SELECT status, accepted, rejected, duplicates FROM ingest_requests WHERE project_id = $1 AND key = $2", conn);
        read.Parameters.Add(new NpgsqlParameter<long> { TypedValue = projectId });
        read.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key });
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return new ClaimResult(ClaimState.InProgress);
        return reader.GetString(0) == "done"
            ? new ClaimResult(ClaimState.Done, new CaptureResponse(reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3)))
            : new ClaimResult(ClaimState.InProgress);
    }

    public async Task CompleteAsync(long projectId, string key, CaptureResponse response, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            UPDATE ingest_requests SET status = 'done', accepted = $3, rejected = $4, duplicates = $5, completed_at = now()
            WHERE project_id = $1 AND key = $2
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = projectId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = response.Accepted });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = response.Rejected });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = response.Duplicates });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task ReleaseAsync(long projectId, string key, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("DELETE FROM ingest_requests WHERE project_id = $1 AND key = $2 AND status = 'pending'", conn);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = projectId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = key });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> PurgeAsync(TimeSpan olderThan, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("DELETE FROM ingest_requests WHERE created_at < now() - make_interval(secs => $1)", conn);
        cmd.Parameters.Add(new NpgsqlParameter<double> { TypedValue = olderThan.TotalSeconds });
        return await cmd.ExecuteNonQueryAsync(ct);
    }
}
