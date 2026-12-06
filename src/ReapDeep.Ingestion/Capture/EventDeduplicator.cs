using ReapDeep.Ingestion.Infrastructure;
using StackExchange.Redis;

namespace ReapDeep.Ingestion.Capture;

public sealed class EventDeduplicator(RedisConnection redis, IngestionOptions options)
{
    readonly TimeSpan _window = options.DedupWindow;

    const string Claim = """
        local result = {}
        for i = 1, #KEYS do
            if redis.call('SET', KEYS[i], '1', 'NX', 'PX', ARGV[1]) then result[i] = 1 else result[i] = 0 end
        end
        return result
        """;

    public static string Key(long projectId, string eventId) => $"dedup:{projectId}:{eventId}";

    public static bool[] MapFreshness(int count, IReadOnlyList<int> indexes, IReadOnlyList<long> claims)
    {
        var fresh = new bool[count];
        Array.Fill(fresh, true);
        for (var i = 0; i < indexes.Count; i++)
            fresh[indexes[i]] = claims[i] == 1;
        return fresh;
    }

    public async Task<bool[]> ClaimAsync(long projectId, IReadOnlyList<string?> eventIds)
    {
        var fresh = new bool[eventIds.Count];
        Array.Fill(fresh, true);
        if (redis.Database is not { } db) return fresh;
        var keys = new List<RedisKey>(eventIds.Count);
        var indexes = new List<int>(eventIds.Count);
        for (var i = 0; i < eventIds.Count; i++)
            if (eventIds[i] is { } id)
            {
                keys.Add(Key(projectId, id));
                indexes.Add(i);
            }
        if (keys.Count == 0) return fresh;
        try
        {
            var result = await db.ScriptEvaluateAsync(Claim, keys.ToArray(), [(RedisValue)(long)_window.TotalMilliseconds]);
            var claims = new long[indexes.Count];
            for (var i = 0; i < claims.Length; i++) claims[i] = (long)result[i];
            return MapFreshness(eventIds.Count, indexes, claims);
        }
        catch (Exception ex) when (RedisConnection.IsTransient(ex))
        {
            redis.Warn(ex);
            Array.Fill(fresh, true);
            return fresh;
        }
    }

    public async Task ReleaseAsync(long projectId, IReadOnlyCollection<string> eventIds)
    {
        if (eventIds.Count == 0 || redis.Database is not { } db) return;
        try
        {
            await db.KeyDeleteAsync(eventIds.Select(id => (RedisKey)Key(projectId, id)).ToArray());
        }
        catch (Exception ex) when (RedisConnection.IsTransient(ex))
        {
            redis.Warn(ex);
        }
    }
}
