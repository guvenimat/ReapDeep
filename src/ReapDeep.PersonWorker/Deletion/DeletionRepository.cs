using Dapper;
using Npgsql;
using ReapDeep.PersonWorker.Cohorts;

namespace ReapDeep.PersonWorker.Deletion;

public sealed class DeletionRepository(NpgsqlDataSource db)
{
    public sealed record PendingProjectRecord(long Id, long ProjectId, string Name);

    public async Task<DeletionScope> BeginAsync(CancellationToken ct)
    {
        var conn = await db.OpenConnectionAsync(ct);
        return new DeletionScope(conn, await conn.BeginTransactionAsync(ct));
    }

    public async Task<List<PendingProjectRecord>> PendingProjectsAsync(int delaySeconds, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<PendingProjectRecord>("""
            SELECT id, project_id, name FROM project_deletions
            WHERE completed_at IS NULL AND requested_at < now() - make_interval(secs => @Delay)
            ORDER BY requested_at LIMIT 5
            """, new { Delay = (double)delaySeconds })).AsList();
    }

    public async Task CompleteProjectAsync(long id, string? error, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("""
            UPDATE project_deletions SET completed_at = CASE WHEN @Error IS NULL THEN now() END, last_error = @Error WHERE id = @Id
            """, new { Id = id, Error = error });
    }
}

public sealed class DeletionScope(NpgsqlConnection conn, NpgsqlTransaction tx) : IAsyncDisposable
{
    public async Task<List<DeletionRequest>> ClaimAsync(DateTime cutoff, int limit) =>
        (await conn.QueryAsync<DeletionRequest>("""
            SELECT id, project_id, target_type, target_id FROM deletion_requests
            WHERE processed_at IS NULL AND requested_at < @Cutoff
            ORDER BY id LIMIT @Limit FOR UPDATE SKIP LOCKED
            """, new { Cutoff = cutoff, Limit = limit }, tx)).AsList();

    public async Task<DeletionTransaction> ProjectAsync(long projectId, IReadOnlyList<DeletionRequest> requests)
    {
        await CohortRepository.ExcludeRefreshesAsync(conn, tx, projectId);
        return new DeletionTransaction(conn, tx, projectId, requests);
    }

    public Task MarkProcessedAsync(long[] requestIds) =>
        conn.ExecuteAsync("UPDATE deletion_requests SET processed_at = now() WHERE id = ANY(@Ids)", new { Ids = requestIds }, tx);

    public Task CommitAsync(CancellationToken ct) => tx.CommitAsync(ct);

    public async ValueTask DisposeAsync()
    {
        await tx.DisposeAsync();
        await conn.DisposeAsync();
    }
}
