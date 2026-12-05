using Dapper;
using Npgsql;
using ReapDeep.Analytics.Groups;

namespace ReapDeep.PersonWorker.Groups;

public sealed record GroupChange(long ProjectId, string GroupType, string GroupKey, DateTime UpdatedAt);

public sealed class GroupTransaction(NpgsqlConnection conn, NpgsqlTransaction tx, long projectId, GroupsOptions options)
{
    internal sealed record GroupStateRecord(string Properties, string PropertyTimes, DateTime UpdatedAt);

    public Task LockAsync(string groupType, string groupKey) =>
        AcquireAsync($"group-sync:{projectId}:{groupType}:{groupKey}");

    public async Task<bool> EnsureTypeAsync(string name, CancellationToken ct)
    {
        await AcquireAsync($"group-types:{projectId}");

        var deleted = await conn.QuerySingleOrDefaultAsync<bool?>(
            "SELECT deleted_at IS NOT NULL FROM group_types WHERE project_id = @ProjectId AND name = @Name",
            new { ProjectId = projectId, Name = name }, tx);
        if (deleted is { } isDeleted)
        {
            if (isDeleted) return false;
            await AcquireAsync($"group-type:{projectId}:{name}");
            return true;
        }

        var inserted = await conn.ExecuteAsync("""
            INSERT INTO group_types (project_id, name)
            SELECT @ProjectId, @Name
            WHERE (SELECT count(*) FROM group_types gt
                   WHERE gt.project_id = @ProjectId AND gt.deleted_at IS NULL) < @MaxTypes
            ON CONFLICT (project_id, name) DO NOTHING
            """, new { ProjectId = projectId, Name = name, MaxTypes = options.MaxTypes }, tx);
        if (inserted == 0) return false;
        await AcquireAsync($"group-type:{projectId}:{name}");
        return true;
    }

    public async Task<GroupChange?> UpsertAsync(GroupIdentifyEvent e, CancellationToken ct)
    {
        await AcquireAsync($"group-type:{projectId}:{e.GroupType}");

        var existing = await conn.QuerySingleOrDefaultAsync<GroupStateRecord>("""
            SELECT properties::text AS properties, property_times::text AS propertytimes, updated_at AS updatedat
            FROM groups
            WHERE project_id = @ProjectId AND group_type = @GroupType AND group_key = @GroupKey
            FOR UPDATE
            """, new { ProjectId = projectId, GroupType = e.GroupType, GroupKey = e.GroupKey }, tx);

        var eventAt = DateTime.UnixEpoch.AddTicks(e.TimestampMicros * 10);
        var change = GroupPropertyRules.Apply(existing?.Properties, existing?.PropertyTimes,
            e.Changes.Set, e.Changes.SetOnce, e.Changes.Unset, e.TimestampMicros);
        if (existing is not null && !change.Changed) return null;

        string? updated = null;
        if (existing is null)
        {
            updated = await conn.ExecuteScalarAsync<string?>("""
                INSERT INTO groups (project_id, group_type, group_key, properties, property_times, created_at, updated_at, last_seen_at, synced_at)
                VALUES (@ProjectId, @GroupType, @GroupKey, @Properties::jsonb, @Times::jsonb, @EventAt, @EventAt, @EventAt, NULL)
                RETURNING to_char(updated_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS.US')
                """, new
            {
                ProjectId = projectId, e.GroupType, e.GroupKey, Properties = change.PropertiesJson, Times = change.TimesJson, EventAt = eventAt,
            }, tx);
        }
        else
        {
            updated = await conn.ExecuteScalarAsync<string?>("""
                UPDATE groups SET
                    properties = @Properties::jsonb,
                    property_times = @Times::jsonb,
                    created_at = LEAST(created_at, @EventAt),
                    updated_at = GREATEST(updated_at, @EventAt),
                    last_seen_at = GREATEST(last_seen_at, @EventAt),
                    synced_at = NULL
                WHERE project_id = @ProjectId AND group_type = @GroupType AND group_key = @GroupKey
                RETURNING to_char(updated_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS.US')
                """, new
            {
                ProjectId = projectId, e.GroupType, e.GroupKey, Properties = change.PropertiesJson, Times = change.TimesJson, EventAt = eventAt,
            }, tx);
        }

        return updated is null ? null : new GroupChange(projectId, e.GroupType, e.GroupKey,
            DateTime.Parse(updated, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal));
    }

    async Task AcquireAsync(string key) =>
        await conn.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(@Key, 0))", new { Key = key }, tx);
}
