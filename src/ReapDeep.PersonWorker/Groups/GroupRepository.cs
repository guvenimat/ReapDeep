using Dapper;
using Npgsql;

namespace ReapDeep.PersonWorker.Groups;

public sealed class GroupRepository(NpgsqlDataSource db)
{
    public sealed record GroupSyncRecord(long ProjectId, string GroupType, string GroupKey, string Properties, DateTime UpdatedAt);
    public sealed record GroupDeletionRecord(long Id, long ProjectId, string GroupType, string? GroupKey);
    internal sealed record GroupSyncStateRecord(long ProjectId, string GroupType, string GroupKey, string Properties, DateTime UpdatedAt, DateTime? SyncedAt);
    internal sealed record GroupDeletionStateRecord(long Id, long ProjectId, string GroupType, string? GroupKey);

    public async Task<List<GroupSyncRecord>> PendingSyncAsync(int limit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<GroupSyncRecord>("""
            SELECT project_id AS projectid, group_type AS grouptype, group_key AS groupkey,
                   properties::text AS properties, updated_at AS updatedat
            FROM groups
            WHERE synced_at IS NULL OR synced_at < updated_at
            ORDER BY updated_at
            LIMIT @Limit
            """, new { Limit = limit })).AsList();
    }

    public async Task<GroupSyncLock?> LockForSyncAsync(long projectId, string groupType, string groupKey, CancellationToken ct)
    {
        var conn = await db.OpenConnectionAsync(ct);
        var tx = await conn.BeginTransactionAsync(ct);
        var lockScope = new GroupSyncLock(conn, tx);
        try
        {
            await lockScope.AcquireAsync($"group-type:{projectId}:{groupType}", ct);
            await lockScope.AcquireAsync($"group-sync:{projectId}:{groupType}:{groupKey}", ct);

            var state = await conn.QuerySingleOrDefaultAsync<GroupSyncStateRecord>("""
                SELECT project_id AS projectid, group_type AS grouptype, group_key AS groupkey,
                       properties::text AS properties, updated_at AS updatedat, synced_at AS syncedat
                FROM groups
                WHERE project_id = @ProjectId AND group_type = @GroupType AND group_key = @GroupKey
                FOR UPDATE
                """, new { ProjectId = projectId, GroupType = groupType, GroupKey = groupKey }, tx);
            if (state is null || state.SyncedAt is { } synced && synced >= state.UpdatedAt)
            {
                await lockScope.DisposeAsync();
                return null;
            }

            return lockScope.With(state);
        }
        catch
        {
            await lockScope.DisposeAsync();
            throw;
        }
    }

    public async Task<int> PruneDeletionsAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteAsync("DELETE FROM group_deletions WHERE processed_at < now() - interval '1 day'");
    }

    public async Task<GroupDeletionLock?> ClaimDeletionAsync(CancellationToken ct)
    {
        var conn = await db.OpenConnectionAsync(ct);
        var tx = await conn.BeginTransactionAsync(ct);
        var record = await conn.QuerySingleOrDefaultAsync<GroupDeletionStateRecord>("""
            SELECT id, project_id AS projectid, group_type AS grouptype, group_key AS groupkey
            FROM group_deletions
            WHERE processed_at IS NULL
            ORDER BY id
            LIMIT 1
            FOR UPDATE SKIP LOCKED
            """, transaction: tx);
        if (record is null)
        {
            await tx.RollbackAsync(ct);
            await tx.DisposeAsync();
            await conn.DisposeAsync();
            return null;
        }

        var scope = new GroupDeletionLock(conn, tx, new GroupDeletionRecord(record.Id, record.ProjectId, record.GroupType, record.GroupKey));
        try
        {
            await scope.AcquireAsync($"group-type:{record.ProjectId}:{record.GroupType}", ct);
            if (record.GroupKey is not null)
                await scope.AcquireAsync($"group-sync:{record.ProjectId}:{record.GroupType}:{record.GroupKey}", ct);
            return scope;
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }
}

public sealed class GroupSyncLock(NpgsqlConnection conn, NpgsqlTransaction tx) : IAsyncDisposable
{
    GroupRepository.GroupSyncStateRecord? _state;
    bool _completed;

    public string Properties => _state!.Properties;
    public DateTime UpdatedAt => _state!.UpdatedAt;

    internal GroupSyncLock With(GroupRepository.GroupSyncStateRecord state)
    {
        _state = state;
        return this;
    }

    internal Task AcquireAsync(string key, CancellationToken ct) =>
        conn.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(@Key, 0))", new { Key = key }, tx);

    public async Task MarkSyncedAsync(CancellationToken ct)
    {
        await conn.ExecuteAsync("""
            UPDATE groups SET synced_at = @UpdatedAt
            WHERE project_id = @ProjectId AND group_type = @GroupType AND group_key = @GroupKey
              AND updated_at = @UpdatedAt
            """, new { ProjectId = _state!.ProjectId, _state.GroupType, _state.GroupKey, UpdatedAt = _state.UpdatedAt }, tx);
    }

    public async Task CommitAsync(CancellationToken ct)
    {
        await tx.CommitAsync(ct);
        _completed = true;
    }

    internal async Task RollbackAsync() => await tx.RollbackAsync();

    public async ValueTask DisposeAsync()
    {
        if (!_completed) await tx.RollbackAsync();
        await tx.DisposeAsync();
        await conn.DisposeAsync();
    }
}

public sealed class GroupDeletionLock(NpgsqlConnection conn, NpgsqlTransaction tx,
    GroupRepository.GroupDeletionRecord record) : IAsyncDisposable
{
    public GroupRepository.GroupDeletionRecord Record => record;
    bool _completed;

    internal Task AcquireAsync(string key, CancellationToken ct) =>
        conn.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(@Key, 0))", new { Key = key }, tx);

    public async Task CompleteAsync(CancellationToken ct)
    {
        await conn.ExecuteAsync("UPDATE group_deletions SET processed_at = now() WHERE id = @Id", new { record.Id }, tx);
        await tx.CommitAsync(ct);
        _completed = true;
    }

    public async ValueTask DisposeAsync()
    {
        if (!_completed) await tx.RollbackAsync();
        await tx.DisposeAsync();
        await conn.DisposeAsync();
    }
}
