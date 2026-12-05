using System.Globalization;
using StackExchange.Redis;
using ReapDeep.Ingestion.Infrastructure;

namespace ReapDeep.Ingestion.Replay;

public sealed class ReplayQuota(RedisConnection redis, ReplayOptions options)
{
    const string Reserve = """
        local used = tonumber(redis.call('GET', KEYS[1]) or '0')
        local n = tonumber(ARGV[1])
        if used + n > tonumber(ARGV[2]) then return 0 end
        redis.call('INCRBY', KEYS[1], n)
        redis.call('PEXPIRE', KEYS[1], ARGV[3])
        return 1
        """;

    public static string WindowKey(long projectId, DateTime utcNow) =>
        string.Create(CultureInfo.InvariantCulture, $"replay:{projectId}:{utcNow.Ticks / TimeSpan.TicksPerMinute}");

    public async Task<bool> TryReserveAsync(long projectId, int chunks)
    {
        if (chunks == 0 || options.ChunksPerMinute <= 0 || redis.Database is not { } db) return true;
        try
        {
            var result = await db.ScriptEvaluateAsync(Reserve, [WindowKey(projectId, DateTime.UtcNow)], [chunks, options.ChunksPerMinute, 120_000]);
            return (long)result == 1;
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            redis.Warn(ex);
            return true;
        }
    }
}
