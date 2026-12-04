using Dapper;
using Npgsql;

namespace ReapDeep.PersonWorker.Cohorts;

public sealed class FlagCohortRepository(NpgsqlDataSource db)
{
    public sealed record PendingCohortRecord(long Id, long ProjectId, long ActiveVersion);

    const string Referenced = """
        EXISTS (SELECT 1 FROM feature_flags f WHERE f.project_id = c.project_id AND f.enabled
                AND jsonb_path_exists(f.conditions, '$[*] ? ((@.op == "in_cohort" || @.op == "not_in_cohort") && @.value == $id)', jsonb_build_object('id', c.id)))
        """;

    public async Task<List<PendingCohortRecord>> PendingAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<PendingCohortRecord>($"""
            SELECT c.id, c.project_id, c.active_version FROM cohorts c
            WHERE c.active_version IS NOT NULL AND c.flag_synced_version IS DISTINCT FROM c.active_version AND {Referenced}
            ORDER BY c.id LIMIT 20
            """)).AsList();
    }

    public async Task<int> ReleaseUnusedAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync($"""
            WITH unused AS (
                UPDATE cohorts c SET flag_synced_version = NULL, flag_synced_at = now(), flag_sync_error = NULL
                WHERE c.flag_synced_version IS NOT NULL AND NOT {Referenced} RETURNING c.id)
            DELETE FROM flag_cohort_members m USING unused u WHERE m.cohort_id = u.id
            """);
    }

    public async Task ReplaceMembersAsync(PendingCohortRecord cohort, IReadOnlyList<string> ids, int insertBatch, string? error, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync("DELETE FROM flag_cohort_members WHERE cohort_id = @Id", new { cohort.Id }, tx);
        foreach (var chunk in ids.Chunk(insertBatch))
            await conn.ExecuteAsync("INSERT INTO flag_cohort_members (cohort_id, distinct_id) SELECT @Id, unnest(@Ids) ON CONFLICT DO NOTHING",
                new { cohort.Id, Ids = chunk }, tx);
        await conn.ExecuteAsync("""
            UPDATE cohorts SET flag_synced_version = @Version, flag_synced_at = now(), flag_sync_error = @Error WHERE id = @Id
            """, new { cohort.Id, Version = cohort.ActiveVersion, Error = error }, tx);
        await tx.CommitAsync(ct);
    }
}
