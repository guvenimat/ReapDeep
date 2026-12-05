using System.Security.Cryptography;
using System.Text;
using MySqlConnector;
using Npgsql;

namespace ReapDeep.Migrations;

public sealed class MigrationRepository(NpgsqlConnection conn)
{
    const long LockId = 7130;

    public Task LockAsync() => ExecAsync($"SELECT pg_advisory_lock({LockId})");

    public Task UnlockAsync() => ExecAsync($"SELECT pg_advisory_unlock({LockId})");

    public Task EnsureHistoryAsync() => ExecAsync("""
        CREATE TABLE IF NOT EXISTS schema_migrations (
            target      TEXT        NOT NULL,
            version     TEXT        NOT NULL,
            name        TEXT        NOT NULL,
            applied_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
            PRIMARY KEY (target, version)
        )
        """);

    public async Task<HashSet<string>> AppliedAsync(string target)
    {
        var versions = new HashSet<string>(StringComparer.Ordinal);
        await using var cmd = new NpgsqlCommand("SELECT version FROM schema_migrations WHERE target = $1", conn) { Parameters = { new() { Value = target } } };
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) versions.Add(reader.GetString(0));
        return versions;
    }

    public async Task RecordAsync(Migration m, NpgsqlTransaction? tx = null, string? note = null)
    {
        await using var cmd = new NpgsqlCommand("INSERT INTO schema_migrations (target, version, name) VALUES ($1, $2, $3) ON CONFLICT DO NOTHING", conn, tx)
        {
            Parameters = { new() { Value = m.Target }, new() { Value = m.Version }, new() { Value = m.Name } },
        };
        await cmd.ExecuteNonQueryAsync();
        if (note is not null) Console.WriteLine($"{note} {m.Version}_{m.Name} as applied");
    }

    public async Task BaselinePostgresAsync()
    {
        await using var count = new NpgsqlCommand("SELECT count(*) FROM schema_migrations WHERE target = $1", conn) { Parameters = { new() { Value = MigrationCatalog.Postgres } } };
        if (Convert.ToInt64(await count.ExecuteScalarAsync()) > 0) return;
        await using var exists = new NpgsqlCommand("SELECT to_regclass('public.projects') IS NOT NULL", conn);
        if (await exists.ExecuteScalarAsync() is not true) return;
        await RecordAsync(new Migration(MigrationCatalog.Postgres, "0001", "metadata", ""), note: $"{MigrationCatalog.Postgres}: existing schema, marked");
    }

    public async Task ApplyAsync(Migration m)
    {
        await using var tx = await conn.BeginTransactionAsync();
        await using (var cmd = new NpgsqlCommand(m.Sql, conn, tx)) await cmd.ExecuteNonQueryAsync();
        await RecordAsync(m, tx);
        await tx.CommitAsync();
    }

    public async Task<bool> SeedReadKeyAsync(string key)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO api_keys (project_id, name, key_prefix, key_hash)
            SELECT 1, 'Local read key', left($1, 6), $2
            WHERE EXISTS (SELECT 1 FROM projects WHERE id = 1) AND NOT EXISTS (SELECT 1 FROM api_keys WHERE key_hash = $2)
            """, conn) { Parameters = { new() { Value = key }, new() { Value = hash } } };
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    async Task ExecAsync(string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }
}

public sealed class StarRocksMigrationRepository(MySqlConnection conn)
{
    public async Task<bool> SchemaExistsAsync()
    {
        await using var cmd = new MySqlCommand("SELECT count(*) FROM information_schema.tables WHERE table_schema = 'analytics' AND table_name = 'events'", conn);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync()) > 0;
    }

    public async Task<bool> RoutineLoadExistsAsync(string database, string name)
    {
        await using var cmd = new MySqlCommand(
            "SELECT count(*) FROM information_schema.routine_load_jobs WHERE DB_NAME = @db AND NAME = @name AND STATE NOT IN ('STOPPED', 'CANCELLED')", conn);
        cmd.Parameters.AddWithValue("@db", database);
        cmd.Parameters.AddWithValue("@name", name);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync()) > 0;
    }

    public async Task ExecuteAsync(string statement)
    {
        await using var cmd = new MySqlCommand(statement, conn);
        await cmd.ExecuteNonQueryAsync();
    }
}

public sealed record MigrationSettings(string Postgres, string? StarRocksAdmin, string? ReadApiKey)
{
    static Func<string, string?> _lookup = key => Environment.GetEnvironmentVariable(key.Replace(":", "__"));

    public static void Use(Func<string, string?> lookup) => _lookup = lookup;

    public static string? Get(string key) => _lookup(key.Replace(":", "__"));

    public static MigrationSettings FromEnvironment() => new(
        Get("ConnectionStrings:Postgres") ?? throw new InvalidOperationException("ConnectionStrings__Postgres is not set"),
        Get("ConnectionStrings:StarRocksAdmin") is { Length: > 0 } sr ? sr : null,
        Get("READ_API_KEY") is { Length: > 0 } key ? key : null);
}
