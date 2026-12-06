using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ReapDeep.QueryApi.Infrastructure;
using StackExchange.Redis;

namespace ReapDeep.QueryApi.Sso;

public sealed class SsoTransactionStore(RedisConnection redis, ILogger<SsoTransactionStore> log)
{
    public async Task<bool> SetAsync(string state, SsoTransaction transaction, TimeSpan lifetime)
    {
        if (redis.Database is not { } db)
        {
            log.LogWarning("Redis is not available; SSO sign-in cannot start");
            return false;
        }
        try
        {
            await db.StringSetAsync(Key(state), JsonSerializer.Serialize(transaction, AppJsonContext.Default.SsoTransaction), lifetime);
            return true;
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            redis.Warn(ex);
            return false;
        }
    }

    public async Task<SsoTransaction?> TakeAsync(string state)
    {
        if (redis.Database is not { } db) return null;
        try
        {
            var value = await db.StringGetDeleteAsync(Key(state));
            return value.IsNull ? null : JsonSerializer.Deserialize(value.ToString(), AppJsonContext.Default.SsoTransaction);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or JsonException)
        {
            redis.Warn(ex);
            return null;
        }
    }

    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    static string Key(string state) => $"sso:tx:{Hash(state)}";
}
