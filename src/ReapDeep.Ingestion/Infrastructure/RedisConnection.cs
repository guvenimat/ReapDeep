using StackExchange.Redis;

namespace ReapDeep.Ingestion.Infrastructure;

public sealed class RedisConnection : IDisposable
{
    readonly ConnectionMultiplexer? _redis;
    readonly ILogger<RedisConnection> _log;
    DateTime _lastWarning = DateTime.MinValue;

    public RedisConnection(IConfiguration cfg, RedisOptions settings, ILogger<RedisConnection> log)
    {
        _log = log;
        var connection = cfg.GetConnectionString("Redis");
        if (string.IsNullOrWhiteSpace(connection))
        {
            log.LogWarning("ConnectionStrings:Redis is not set; duplicate events are not filtered and the ingestion quota is not enforced");
            return;
        }
        var options = ConfigurationOptions.Parse(connection);
        options.AbortOnConnectFail = false;
        options.ConnectTimeout = settings.ConnectTimeoutMilliseconds;
        options.SyncTimeout = settings.OperationTimeoutMilliseconds;
        options.AsyncTimeout = settings.OperationTimeoutMilliseconds;
        if (!string.IsNullOrWhiteSpace(settings.CaFile)) options.TrustIssuer(settings.CaFile);
        _redis = ConnectionMultiplexer.Connect(options);
    }

    public IDatabase? Database => _redis is { IsConnected: true } r ? r.GetDatabase() : null;

    public static bool IsTransient(Exception ex) => ex is RedisException or TimeoutException or OperationCanceledException;

    public void Warn(Exception ex)
    {
        if (DateTime.UtcNow - _lastWarning < TimeSpan.FromSeconds(30)) return;
        _lastWarning = DateTime.UtcNow;
        _log.LogWarning("Redis is unavailable, duplicate events are let through and the ingestion quota is skipped: {Message}", ex.Message);
    }

    public void Dispose() => _redis?.Dispose();
}
