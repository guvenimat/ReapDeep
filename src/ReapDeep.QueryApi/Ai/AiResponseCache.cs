using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Ai;

public interface IAiResponseCache
{
    Task<string?> GetAsync(string key, CancellationToken ct);
    Task SetAsync(string key, string value, TimeSpan ttl, CancellationToken ct);
}

public sealed class RedisAiResponseCache(RedisConnection redis) : IAiResponseCache
{
    public async Task<string?> GetAsync(string key, CancellationToken ct)
    {
        if (redis.Database is not { } database) return null;
        try
        {
            var value = await database.StringGetAsync(key);
            return value.IsNull ? null : value.ToString();
        }
        catch (Exception ex)
        {
            redis.Warn(ex);
            return null;
        }
    }

    public async Task SetAsync(string key, string value, TimeSpan ttl, CancellationToken ct)
    {
        if (redis.Database is not { } database) return;
        try
        {
            await database.StringSetAsync(key, value, ttl);
        }
        catch (Exception ex)
        {
            redis.Warn(ex);
        }
    }
}
