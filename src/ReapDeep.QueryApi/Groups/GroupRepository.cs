using Dapper;
using Npgsql;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Groups;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Groups;

public sealed class GroupRepository(NpgsqlDataSource db, GroupsOptions options)
{
    internal sealed record GroupRecord(string GroupType, string GroupKey, string Properties, DateTime UpdatedAt)
    {
        public GroupRow ToContract() => new(GroupType, GroupKey, JsonText.Parse(Properties), UpdatedAt);
    }

    internal sealed record GroupTypeRecord(string Name, DateTime CreatedAt);
    internal sealed record GroupTypeStateRecord(DateTime? DeletedAt);

    public enum TypeChangeResult { NotFound, Changed, AlreadyDeleted, NotDeleted, LimitReached }

    public async Task<List<GroupRow>> ListAsync(long projectId, string type, string? search, string? cursor, int limit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<GroupRecord>("""
            SELECT group_type AS grouptype, group_key AS groupkey, properties::text AS properties, updated_at AS updatedat
            FROM groups
            WHERE project_id = @ProjectId
              AND group_type = @GroupType
              AND (@Cursor::text IS NULL OR group_key > @Cursor::text)
              AND (
                    @Prefix::text IS NULL
                    OR group_key LIKE @Prefix::text ESCAPE '\'
                    OR EXISTS (
                        SELECT 1 FROM jsonb_each_text(properties) p
                        WHERE p.value ILIKE @Pattern::text ESCAPE '\'
                    )
                  )
            ORDER BY group_key
            LIMIT @Limit
            """, new
        {
            ProjectId = projectId,
            GroupType = type,
            Cursor = cursor,
            Prefix = search is null ? null : EscapeLike(search) + "%",
            Pattern = search is null ? null : "%" + EscapeLike(search) + "%",
            Limit = limit,
        });
        return rows.Select(r => r.ToContract()).ToList();
    }

    public async Task<GroupRow?> GetAsync(long projectId, string type, string key, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var row = await conn.QuerySingleOrDefaultAsync<GroupRecord>("""
            SELECT group_type AS grouptype, group_key AS groupkey, properties::text AS properties, updated_at AS updatedat
            FROM groups
            WHERE project_id = @ProjectId AND group_type = @GroupType AND group_key = @GroupKey
            """, new { ProjectId = projectId, GroupType = type, GroupKey = key });
        return row?.ToContract();
    }

    public async Task<List<GroupTypeRow>> ListTypesAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<GroupTypeRecord>("""
            SELECT name, created_at AS createdat
            FROM group_types
            WHERE project_id = @ProjectId AND deleted_at IS NULL
            ORDER BY name
            """, new { ProjectId = projectId });
        return rows.Select(r => new GroupTypeRow(r.Name, r.CreatedAt)).ToList();
    }

    public async Task EnsureActiveAsync(long projectId, string type, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var exists = await conn.ExecuteScalarAsync<bool>("""
            SELECT EXISTS (SELECT 1 FROM group_types
                           WHERE project_id = @ProjectId AND name = @Name AND deleted_at IS NULL)
            """, new { ProjectId = projectId, Name = type });
        if (!exists) throw new ValidationException(GroupErrors.TypeNotFound(type));
    }

    public async Task<bool> DeleteGroupAsync(long projectId, string type, string key, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockAsync(conn, tx, $"group-type:{projectId}:{type}");
        await LockAsync(conn, tx, $"group-sync:{projectId}:{type}:{key}");
        var deleted = await conn.ExecuteAsync("""
            DELETE FROM groups
            WHERE project_id = @ProjectId AND group_type = @GroupType AND group_key = @GroupKey
            """, new { ProjectId = projectId, GroupType = type, GroupKey = key }, tx);
        if (deleted == 0)
        {
            await tx.RollbackAsync(ct);
            return false;
        }
        await conn.ExecuteAsync("""
            INSERT INTO group_deletions (project_id, group_type, group_key)
            VALUES (@ProjectId, @GroupType, @GroupKey)
            """, new { ProjectId = projectId, GroupType = type, GroupKey = key }, tx);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<TypeChangeResult> DeleteTypeAsync(long projectId, string type, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockAsync(conn, tx, $"group-types:{projectId}");
        var state = await conn.QuerySingleOrDefaultAsync<GroupTypeStateRecord>(
            "SELECT deleted_at AS deletedat FROM group_types WHERE project_id = @ProjectId AND name = @Name FOR UPDATE",
            new { ProjectId = projectId, Name = type }, tx);
        if (state is null)
        {
            await tx.RollbackAsync(ct);
            return TypeChangeResult.NotFound;
        }
        if (state.DeletedAt is not null)
        {
            await tx.RollbackAsync(ct);
            return TypeChangeResult.AlreadyDeleted;
        }
        await conn.ExecuteAsync("UPDATE group_types SET deleted_at = now() WHERE project_id = @ProjectId AND name = @Name",
            new { ProjectId = projectId, Name = type }, tx);
        await conn.ExecuteAsync("DELETE FROM groups WHERE project_id = @ProjectId AND group_type = @Name",
            new { ProjectId = projectId, Name = type }, tx);
        await conn.ExecuteAsync("""
            INSERT INTO group_deletions (project_id, group_type, group_key)
            VALUES (@ProjectId, @GroupType, NULL)
            """, new { ProjectId = projectId, GroupType = type }, tx);
        await tx.CommitAsync(ct);
        return TypeChangeResult.Changed;
    }

    public async Task<TypeChangeResult> RestoreTypeAsync(long projectId, string type, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await LockAsync(conn, tx, $"group-types:{projectId}");
        var state = await conn.QuerySingleOrDefaultAsync<GroupTypeStateRecord>(
            "SELECT deleted_at AS deletedat FROM group_types WHERE project_id = @ProjectId AND name = @Name FOR UPDATE",
            new { ProjectId = projectId, Name = type }, tx);
        if (state is null)
        {
            await tx.RollbackAsync(ct);
            return TypeChangeResult.NotFound;
        }
        if (state.DeletedAt is null)
        {
            await tx.RollbackAsync(ct);
            return TypeChangeResult.NotDeleted;
        }
        var active = await conn.ExecuteScalarAsync<long>("""
            SELECT count(*) FROM group_types
            WHERE project_id = @ProjectId AND deleted_at IS NULL
            """, new { ProjectId = projectId }, tx);
        if (active >= options.MaxTypes)
        {
            await tx.RollbackAsync(ct);
            return TypeChangeResult.LimitReached;
        }
        await conn.ExecuteAsync("UPDATE group_types SET deleted_at = NULL WHERE project_id = @ProjectId AND name = @Name",
            new { ProjectId = projectId, Name = type }, tx);
        await tx.CommitAsync(ct);
        return TypeChangeResult.Changed;
    }

    static Task LockAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string key) =>
        conn.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(@Key, 0))", new { Key = key }, tx);

    static string EscapeLike(string s) => s.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
}
