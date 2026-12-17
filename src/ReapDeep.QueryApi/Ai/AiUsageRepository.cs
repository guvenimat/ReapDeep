using Dapper;
using Npgsql;

namespace ReapDeep.QueryApi.Ai;

public sealed record AiUsageDelta(long Calls, long FailedCalls, long CacheHits, long InputTokens, long CachedInputTokens, long OutputTokens, long CostMicroUsd);
public sealed record AiUsageTotals(long Calls, long FailedCalls, long CacheHits, long InputTokens, long CachedInputTokens, long OutputTokens, decimal CostUsd);
public sealed record AiUsageTaskRow(string Task, long Calls, long FailedCalls, long CacheHits, long InputTokens, long CachedInputTokens, long OutputTokens, decimal CostUsd);
public sealed record AiUsageProviderRow(string Provider, string Model, long Calls, long FailedCalls, long CacheHits, long InputTokens, long CachedInputTokens, long OutputTokens, decimal CostUsd);
public sealed record AiUsageDayRow(DateOnly Day, long Calls, decimal CostUsd);
public sealed record AiUsageResponse(int Days, AiUsageTotals Totals, List<AiUsageTaskRow> ByTask, List<AiUsageProviderRow> ByProvider, List<AiUsageDayRow> ByDay);

public interface IAiUsageStore
{
    Task RecordAsync(long projectId, string task, string provider, string model, AiUsageDelta delta, CancellationToken ct);
    Task<AiUsageResponse> QueryAsync(long organizationId, IReadOnlyCollection<long> projectIds, int days, CancellationToken ct);
}

public sealed class AiUsageRepository(NpgsqlDataSource db) : IAiUsageStore
{
    public sealed record TotalsRecord(long Calls, long FailedCalls, long CacheHits, long InputTokens, long CachedInputTokens, long OutputTokens, long CostMicroUsd);
    public sealed record TaskRecord(string Task, long Calls, long FailedCalls, long CacheHits, long InputTokens, long CachedInputTokens, long OutputTokens, long CostMicroUsd);
    public sealed record ProviderRecord(string Provider, string Model, long Calls, long FailedCalls, long CacheHits, long InputTokens, long CachedInputTokens, long OutputTokens, long CostMicroUsd);
    public sealed record DayRecord(DateOnly Day, long Calls, long CostMicroUsd);

    const string Filter = "\n" + """
        FROM ai_usage_tasks u
        JOIN projects p ON p.id = u.project_id
        WHERE p.organization_id = @OrganizationId
          AND p.id = ANY(@ProjectIds)
          AND u.day >= (now() AT TIME ZONE 'UTC')::date - (@Days - 1)
        """;

    public async Task RecordAsync(long projectId, string task, string provider, string model, AiUsageDelta delta, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO ai_usage_tasks
                (project_id, day, task, provider, model, calls, failed_calls, cache_hits, input_tokens, cached_input_tokens, output_tokens, cost_micro_usd)
            VALUES
                ($1, (now() AT TIME ZONE 'UTC')::date, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11)
            ON CONFLICT (project_id, day, task, provider, model) DO UPDATE SET
                calls = ai_usage_tasks.calls + EXCLUDED.calls,
                failed_calls = ai_usage_tasks.failed_calls + EXCLUDED.failed_calls,
                cache_hits = ai_usage_tasks.cache_hits + EXCLUDED.cache_hits,
                input_tokens = ai_usage_tasks.input_tokens + EXCLUDED.input_tokens,
                cached_input_tokens = ai_usage_tasks.cached_input_tokens + EXCLUDED.cached_input_tokens,
                output_tokens = ai_usage_tasks.output_tokens + EXCLUDED.output_tokens,
                cost_micro_usd = ai_usage_tasks.cost_micro_usd + EXCLUDED.cost_micro_usd
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = projectId });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = task });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = provider });
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = model });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = ToInt(delta.Calls) });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = ToInt(delta.FailedCalls) });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = ToInt(delta.CacheHits) });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = delta.InputTokens });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = delta.CachedInputTokens });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = delta.OutputTokens });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = delta.CostMicroUsd });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<AiUsageResponse> QueryAsync(long organizationId, IReadOnlyCollection<long> projectIds, int days, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var parameters = new { OrganizationId = organizationId, ProjectIds = projectIds.ToArray(), Days = days };
        var totals = await conn.QuerySingleAsync<TotalsRecord>("""
            SELECT COALESCE(SUM(u.calls), 0)::bigint AS calls, COALESCE(SUM(u.failed_calls), 0)::bigint AS failed_calls,
                   COALESCE(SUM(u.cache_hits), 0)::bigint AS cache_hits, COALESCE(SUM(u.input_tokens), 0)::bigint AS input_tokens,
                   COALESCE(SUM(u.cached_input_tokens), 0)::bigint AS cached_input_tokens, COALESCE(SUM(u.output_tokens), 0)::bigint AS output_tokens,
                   COALESCE(SUM(u.cost_micro_usd), 0)::bigint AS cost_micro_usd
            """ + Filter, parameters, tx);
        var tasks = (await conn.QueryAsync<TaskRecord>("""
            SELECT u.task AS task, SUM(u.calls)::bigint AS calls, SUM(u.failed_calls)::bigint AS failed_calls, SUM(u.cache_hits)::bigint AS cache_hits,
                   SUM(u.input_tokens)::bigint AS input_tokens, SUM(u.cached_input_tokens)::bigint AS cached_input_tokens,
                   SUM(u.output_tokens)::bigint AS output_tokens, SUM(u.cost_micro_usd)::bigint AS cost_micro_usd
            """ + Filter + " GROUP BY u.task ORDER BY u.task", parameters, tx)).AsList();
        var providers = (await conn.QueryAsync<ProviderRecord>("""
            SELECT u.provider AS provider, u.model AS model, SUM(u.calls)::bigint AS calls, SUM(u.failed_calls)::bigint AS failed_calls,
                   SUM(u.cache_hits)::bigint AS cache_hits, SUM(u.input_tokens)::bigint AS input_tokens,
                   SUM(u.cached_input_tokens)::bigint AS cached_input_tokens, SUM(u.output_tokens)::bigint AS output_tokens,
                   SUM(u.cost_micro_usd)::bigint AS cost_micro_usd
            """ + Filter + " GROUP BY u.provider, u.model ORDER BY u.provider, u.model", parameters, tx)).AsList();
        var byDay = (await conn.QueryAsync<DayRecord>("""
            SELECT u.day AS day, SUM(u.calls)::bigint AS calls, SUM(u.cost_micro_usd)::bigint AS cost_micro_usd
            """ + Filter + " GROUP BY u.day ORDER BY u.day", parameters, tx)).AsList();
        await tx.CommitAsync(ct);
        return new AiUsageResponse(days,
            new AiUsageTotals(totals.Calls, totals.FailedCalls, totals.CacheHits, totals.InputTokens, totals.CachedInputTokens, totals.OutputTokens, Usd(totals.CostMicroUsd)),
            [.. tasks.Select(t => new AiUsageTaskRow(t.Task, t.Calls, t.FailedCalls, t.CacheHits, t.InputTokens, t.CachedInputTokens, t.OutputTokens, Usd(t.CostMicroUsd)))],
            [.. providers.Select(p => new AiUsageProviderRow(p.Provider, p.Model, p.Calls, p.FailedCalls, p.CacheHits, p.InputTokens, p.CachedInputTokens, p.OutputTokens, Usd(p.CostMicroUsd)))],
            [.. byDay.Select(d => new AiUsageDayRow(d.Day, d.Calls, Usd(d.CostMicroUsd)))]);
    }

    static decimal Usd(long microUsd) => microUsd / 1_000_000m;
    static int ToInt(long value) => checked((int)value);
}
