using Dapper;
using Npgsql;

namespace ReapDeep.QueryApi.Currency;

public sealed class CurrencyRepository(NpgsqlDataSource db)
{
    internal sealed record BaseCurrencyRecord(string? BaseCurrency);
    internal sealed record RateRecord(string Currency, double Rate);

    public async Task<CurrencySettings> GetAsync(long projectId, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var project = await conn.QuerySingleAsync<BaseCurrencyRecord>(
            "SELECT base_currency FROM projects WHERE id = @ProjectId", new { ProjectId = projectId });
        var rates = await conn.QueryAsync<RateRecord>(
            "SELECT currency, rate::float8 AS rate FROM currency_rates WHERE project_id = @ProjectId ORDER BY currency",
            new { ProjectId = projectId });
        return new CurrencySettings(project.BaseCurrency, rates.Select(r => new CurrencyRate(r.Currency, r.Rate)).ToList());
    }

    public async Task SetBaseAsync(long projectId, string? baseCurrency, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync("UPDATE projects SET base_currency = @BaseCurrency WHERE id = @ProjectId",
            new { ProjectId = projectId, BaseCurrency = baseCurrency });
    }

    public async Task ReplaceRatesAsync(long projectId, IReadOnlyList<CurrencyRate> rates, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await ReplaceRatesAsync(conn, tx, projectId, rates, ct);
        await tx.CommitAsync(ct);
    }

    public async Task SaveAsync(long projectId, CurrencySettings settings, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync("UPDATE projects SET base_currency = @BaseCurrency WHERE id = @ProjectId",
            new { ProjectId = projectId, BaseCurrency = settings.BaseCurrency }, tx);
        await ReplaceRatesAsync(conn, tx, projectId, settings.Rates, ct);
        await tx.CommitAsync(ct);
    }

    static async Task ReplaceRatesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long projectId, IReadOnlyList<CurrencyRate> rates, CancellationToken ct)
    {
        await conn.ExecuteAsync("DELETE FROM currency_rates WHERE project_id = @ProjectId", new { ProjectId = projectId }, tx);
        foreach (var rate in rates)
            await conn.ExecuteAsync("""
                INSERT INTO currency_rates (project_id, currency, rate, updated_at)
                VALUES (@ProjectId, @Currency, @Rate, now())
                """, new { ProjectId = projectId, Currency = rate.Currency, Rate = (decimal)rate.Rate }, tx);
    }
}
