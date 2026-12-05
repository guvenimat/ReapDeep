using Npgsql;

namespace ReapDeep.PersonWorker.Groups;

public sealed class GroupResolver(NpgsqlDataSource db, GroupsOptions options, GroupSyncService sync, ILogger<GroupResolver> log)
{
    public async Task ProcessAsync(GroupIdentifyEvent e, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var groups = new GroupTransaction(conn, tx, e.ProjectId, options);

        if (!await groups.EnsureTypeAsync(e.GroupType, ct))
        {
            log.LogWarning("Project {Project}: group type {Type} is deleted or the type limit is reached; the group identify event was ignored",
                e.ProjectId, e.GroupType);
            await tx.CommitAsync(ct);
            return;
        }

        await groups.LockAsync(e.GroupType, e.GroupKey);
        var change = await groups.UpsertAsync(e, ct);
        await tx.CommitAsync(ct);
        if (change is not null) await sync.SyncAsync(change, ct);
    }
}
