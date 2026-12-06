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

    public async Task<bool> SetSamlAsync(string relayState, SamlTransaction transaction, TimeSpan lifetime)
    {
        if (redis.Database is not { } db)
        {
            log.LogWarning("Redis is not available; SAML sign-in cannot start");
            return false;
        }
        try
        {
            await db.StringSetAsync(SamlKey(relayState), JsonSerializer.Serialize(transaction, AppJsonContext.Default.SamlTransaction), lifetime);
            return true;
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            redis.Warn(ex);
            return false;
        }
    }

    public async Task<SamlTransaction?> TakeSamlAsync(string relayState)
    {
        if (redis.Database is not { } db) return null;
        try
        {
            var value = await db.StringGetDeleteAsync(SamlKey(relayState));
            return value.IsNull ? null : JsonSerializer.Deserialize(value.ToString(), AppJsonContext.Default.SamlTransaction);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or JsonException)
        {
            redis.Warn(ex);
            return null;
        }
    }

    public async Task<bool> SetCompletionAsync(string ticket, SamlCompletion completion)
    {
        if (redis.Database is not { } db) return false;
        try
        {
            return await db.StringSetAsync(CompletionKey(ticket), JsonSerializer.Serialize(completion, AppJsonContext.Default.SamlCompletion), TimeSpan.FromSeconds(60));
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            redis.Warn(ex);
            return false;
        }
    }

    public async Task<SamlCompletion?> TakeCompletionAsync(string ticket)
    {
        if (redis.Database is not { } db) return null;
        try
        {
            var value = await db.StringGetDeleteAsync(CompletionKey(ticket));
            return value.IsNull ? null : JsonSerializer.Deserialize(value.ToString(), AppJsonContext.Default.SamlCompletion);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or JsonException)
        {
            redis.Warn(ex);
            return null;
        }
    }

    public async Task<bool> TryRecordAssertionAsync(long organizationId, string idpEntityId, string assertionId, DateTimeOffset notOnOrAfter, TimeSpan skew)
    {
        if (redis.Database is not { } db) return false;
        var lifetime = notOnOrAfter + skew - DateTimeOffset.UtcNow;
        if (lifetime < TimeSpan.FromSeconds(1)) lifetime = TimeSpan.FromSeconds(1);
        try
        {
            return await db.StringSetAsync(ReplayKey(organizationId, idpEntityId, assertionId), "1", lifetime, When.NotExists);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            redis.Warn(ex);
            return false;
        }
    }

    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    static string Key(string state) => $"sso:tx:{Hash(state)}";
    static string SamlKey(string relayState) => $"sso:saml:{Hash(relayState)}";
    static string CompletionKey(string ticket) => $"sso:saml:done:{Hash(ticket)}";
    static string ReplayKey(long organizationId, string idpEntityId, string assertionId) =>
        $"sso:saml:replay:{Hash($"{organizationId}:{idpEntityId}:{assertionId}")}";
}
