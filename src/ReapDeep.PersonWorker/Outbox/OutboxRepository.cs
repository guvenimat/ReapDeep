using Dapper;
using Npgsql;

namespace ReapDeep.PersonWorker.Outbox;

public sealed class OutboxRepository(NpgsqlDataSource db)
{
    public sealed record OutboxRecord(long Id, string Topic, string Key, string Payload);
    public sealed record OutboxStatsRecord(long Pending, double OldestSeconds);

    public async Task<OutboxStatsRecord> StatsAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.QuerySingleAsync<OutboxStatsRecord>(
            "SELECT count(*) AS pending, COALESCE(extract(epoch FROM now() - min(created_at)), 0)::float8 AS oldest_seconds FROM person_outbox");
    }

    public async Task<OutboxBatch> ClaimAsync(int limit, CancellationToken ct)
    {
        var conn = await db.OpenConnectionAsync(ct);
        var tx = await conn.BeginTransactionAsync(ct);
        var rows = (await conn.QueryAsync<OutboxRecord>(
            "SELECT id, topic, key, payload::text AS payload FROM person_outbox ORDER BY id LIMIT @Limit FOR UPDATE SKIP LOCKED",
            new { Limit = limit }, tx)).AsList();
        return new OutboxBatch(conn, tx, rows);
    }
}

public sealed class OutboxBatch(NpgsqlConnection conn, NpgsqlTransaction tx, List<OutboxRepository.OutboxRecord> rows) : IAsyncDisposable
{
    public IReadOnlyList<OutboxRepository.OutboxRecord> Rows => rows;

    public async Task CompleteAsync(CancellationToken ct)
    {
        await conn.ExecuteAsync("DELETE FROM person_outbox WHERE id = ANY(@Ids)", new { Ids = rows.Select(r => r.Id).ToArray() }, tx);
        await tx.CommitAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        await tx.DisposeAsync();
        await conn.DisposeAsync();
    }
}
