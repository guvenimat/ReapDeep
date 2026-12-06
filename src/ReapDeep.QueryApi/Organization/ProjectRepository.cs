using Dapper;
using Npgsql;

namespace ReapDeep.QueryApi.Organization;

public sealed class ProjectRepository(NpgsqlDataSource db)
{
    const string Select = """
        SELECT p.id, p.name, p.organization_id, o.name AS organization_name, p.timezone, p.public_key, p.created_at, p.anonymize_ip, p.sensitive_data_scan,
               p.ingest_events_per_second, p.retention_days, p.data_region, p.recommendation_secret
        FROM projects p JOIN organizations o ON o.id = p.organization_id
        """;

    public async Task<ProjectDetail?> GetAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<ProjectDetail>(Select + " WHERE p.id = @Id", new { Id = projectId });
    }

    public async Task<ProjectDetail?> CreateAsync(long currentProjectId, string name, string timezone, string publicKey, string dataRegion, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var id = await conn.ExecuteScalarAsync<long?>("""
            INSERT INTO projects (organization_id, name, public_key, timezone, data_region)
            SELECT c.organization_id, @Name, @PublicKey, @Timezone, @DataRegion FROM projects c
            WHERE c.id = @CurrentProjectId
              AND NOT EXISTS (SELECT 1 FROM projects x WHERE x.organization_id = c.organization_id AND lower(x.name) = lower(@Name))
            RETURNING id
            """, new { CurrentProjectId = currentProjectId, Name = name, PublicKey = publicKey, Timezone = timezone, DataRegion = dataRegion });
        return id is null ? null : await conn.QuerySingleAsync<ProjectDetail>(Select + " WHERE p.id = @Id", new { Id = id.Value });
    }

    public async Task<List<long>> MemberIdsAsync(long organizationId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<long>("SELECT user_id FROM organization_members WHERE organization_id = @OrganizationId",
            new { OrganizationId = organizationId })).AsList();
    }

    public async Task SetAnonymizeIpAsync(long projectId, bool anonymize, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("UPDATE projects SET anonymize_ip = @Anonymize WHERE id = @Id", new { Id = projectId, Anonymize = anonymize });
    }

    public async Task SetSensitiveDataScanAsync(long projectId, bool enabled, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("UPDATE projects SET sensitive_data_scan = @Enabled WHERE id = @Id", new { Id = projectId, Enabled = enabled });
    }

    public async Task<bool?> GetAutocaptureAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT autocapture_enabled FROM projects WHERE id = $1", conn);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = projectId });
        var value = await cmd.ExecuteScalarAsync(ct);
        return value is bool enabled ? enabled : null;
    }

    public async Task SetAutocaptureEnabledAsync(long projectId, bool enabled, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("UPDATE projects SET autocapture_enabled = $2 WHERE id = $1", conn);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = projectId });
        cmd.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = enabled });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<ReplaySettings?> GetReplayAsync(long projectId, CancellationToken ct, int retentionDays)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT replay_enabled, replay_sample_rate FROM projects WHERE id = $1", conn);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = projectId });
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? new ReplaySettings(reader.GetBoolean(0), reader.GetInt32(1), retentionDays) : null;
    }

    public async Task SetReplayAsync(long projectId, bool enabled, int sampleRate, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("UPDATE projects SET replay_enabled = $2, replay_sample_rate = $3 WHERE id = $1", conn);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = projectId });
        cmd.Parameters.Add(new NpgsqlParameter<bool> { TypedValue = enabled });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = sampleRate });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public enum RetentionUpdate
    {
        Updated,
        NotFound,
        ConfirmationRequired,
    }

    public sealed record DataRetentionRow(long Id, string Name, int RetentionDays);

    public async Task<RetentionUpdate> SetDataRetentionAsync(long projectId, int retentionDays, string? confirm, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var current = await conn.QuerySingleOrDefaultAsync<DataRetentionRow>(
            "SELECT id, name, retention_days FROM projects WHERE id = @Id FOR UPDATE", new { Id = projectId }, tx);
        if (current is null) return RetentionUpdate.NotFound;
        if (retentionDays < current.RetentionDays && !string.Equals(confirm?.Trim(), current.Name, StringComparison.Ordinal))
            return RetentionUpdate.ConfirmationRequired;
        if (retentionDays != current.RetentionDays)
        {
            await conn.ExecuteAsync("UPDATE projects SET retention_days = @Days WHERE id = @Id",
                new { Id = projectId, Days = retentionDays }, tx);
            await conn.ExecuteAsync("DELETE FROM project_retention_runs WHERE project_id = @Id", new { Id = projectId }, tx);
        }
        await tx.CommitAsync(ct);
        return RetentionUpdate.Updated;
    }

    public async Task SetRecommendationSecretAsync(long projectId, string secret, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("UPDATE projects SET recommendation_secret = @Secret WHERE id = @Id", new { Id = projectId, Secret = secret });
    }

    public sealed record DeletedProject(List<string> KeyHashes, List<long> MemberIds);
    public readonly record struct DeleteResult(bool LastProject, DeletedProject? Deleted);

    public async Task<DeleteResult> DeleteAsync(long projectId, long requestedBy, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var org = await conn.ExecuteScalarAsync<long?>("SELECT organization_id FROM projects WHERE id = @Id FOR UPDATE", new { Id = projectId }, tx);
        if (org is null) return new DeleteResult(false, null);
        var siblings = await conn.ExecuteScalarAsync<long>("SELECT count(*) FROM projects WHERE organization_id = @Org", new { Org = org.Value }, tx);
        if (siblings <= 1) return new DeleteResult(true, null);
        var keys = (await conn.QueryAsync<string>("SELECT key_hash FROM api_keys WHERE project_id = @Id", new { Id = projectId }, tx)).AsList();
        var members = (await conn.QueryAsync<long>("SELECT user_id FROM organization_members WHERE organization_id = @Org", new { Org = org.Value }, tx)).AsList();
        await conn.ExecuteAsync("""
            INSERT INTO project_deletions (project_id, organization_id, name, requested_by)
            SELECT id, organization_id, name, @UserId FROM projects WHERE id = @Id;
            DELETE FROM projects WHERE id = @Id;
            """, new { Id = projectId, UserId = requestedBy }, tx);
        await tx.CommitAsync(ct);
        return new DeleteResult(false, new DeletedProject(keys, members));
    }
}
