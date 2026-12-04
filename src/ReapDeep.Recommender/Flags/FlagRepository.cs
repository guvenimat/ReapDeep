using Dapper;
using Npgsql;

namespace ReapDeep.Recommender.Flags;

public sealed class FlagRepository(NpgsqlDataSource db)
{
    public sealed record VersionRecord(long Flags, DateTime? Updated, DateTime? CohortsSynced, long SyncedCohorts);
    public sealed record MemberRecord(long CohortId, string DistinctId);
    public sealed record FlagRecord(long ProjectId, string Key, string Salt, int RolloutPercentage, string Variants, string Conditions);

    public async Task<VersionRecord> VersionAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleAsync<VersionRecord>("""
            SELECT count(*) AS flags, max(updated_at) AS updated,
                   (SELECT max(flag_synced_at) FROM cohorts) AS cohorts_synced,
                   (SELECT count(*) FROM cohorts WHERE flag_synced_version IS NOT NULL) AS synced_cohorts
            FROM feature_flags
            """);
    }

    public async Task<List<FlagRecord>> EnabledAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<FlagRecord>("""
            SELECT project_id, key, salt, rollout_percentage, variants::text AS variants, conditions::text AS conditions
            FROM feature_flags WHERE enabled ORDER BY project_id, key
            """)).AsList();
    }

    public async Task<List<MemberRecord>> CohortMembersAsync(long[] cohortIds, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<MemberRecord>(
            "SELECT cohort_id, distinct_id FROM flag_cohort_members WHERE cohort_id = ANY(@Ids)", new { Ids = cohortIds })).AsList();
    }
}
