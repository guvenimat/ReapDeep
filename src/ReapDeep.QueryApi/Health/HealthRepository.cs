using Dapper;
using Npgsql;

namespace ReapDeep.QueryApi.Health;

public sealed class HealthRepository(NpgsqlDataSource db)
{
    public async Task PingAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteScalarAsync<int>("SELECT 1");
    }
}
