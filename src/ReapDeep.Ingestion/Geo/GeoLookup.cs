using System.Net;
using Microsoft.Extensions.Logging;
using ReapDeep.Ingestion.Capture;

namespace ReapDeep.Ingestion.Geo;

public sealed class GeoLookup : IGeoLookup, IDisposable
{
    const string Disabled = "disabled";
    const string Missing = "missing";
    const string Corrupt = "corrupt";
    const string Loaded = "loaded";

    readonly GeoIpOptions _options;
    readonly ILogger<GeoLookup> _log;
    readonly Func<string, IGeoDatabase> _open;
    IGeoDatabase? _database;
    long _stamp;
    string _state = Disabled;
    bool _disposed;

    public GeoLookup(GeoIpOptions options, ILogger<GeoLookup> log) : this(options, log, path => new MaxMindGeoDatabase(path))
    {
    }

    GeoLookup(GeoIpOptions options, ILogger<GeoLookup> log, Func<string, IGeoDatabase> open)
    {
        _options = options;
        _log = log;
        _open = open;
        Load(force: true);
    }

    public static GeoLookup Create(GeoIpOptions options, ILogger<GeoLookup> log, Func<string, IGeoDatabase> open) =>
        new(options, log, open);

    public string? Country(IPAddress ip)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var database = Volatile.Read(ref _database);
            if (database is null)
            {
                IngestionMetrics.GeoLookups.Add(1, new KeyValuePair<string, object?>("result", "disabled"));
                return null;
            }
            try
            {
                var code = CountryCodes.Normalize(database.Country(ip));
                IngestionMetrics.GeoLookups.Add(1, new KeyValuePair<string, object?>("result", code is null ? "miss" : "hit"));
                return code;
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception)
            {
                IngestionMetrics.GeoLookups.Add(1, new KeyValuePair<string, object?>("result", "miss"));
                return null;
            }
        }
        IngestionMetrics.GeoLookups.Add(1, new KeyValuePair<string, object?>("result", "miss"));
        return null;
    }

    public void ReloadIfChanged()
    {
        if (_disposed) return;
        var path = _options.DatabasePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            Unload(Disabled, "GeoIP database path is empty");
            return;
        }

        FileInfo file;
        try
        {
            file = new FileInfo(path);
        }
        catch (Exception ex)
        {
            Unload(Corrupt, $"GeoIP database path {path} is not readable: {ex.Message}");
            return;
        }

        if (!file.Exists)
        {
            Unload(Missing, $"GeoIP database {path} is missing");
            return;
        }

        var stamp = file.LastWriteTimeUtc.Ticks ^ file.Length;
        if (stamp == _stamp && _database is not null) return;
        Load(stamp);
    }

    void Load(bool force)
    {
        if (_disposed) return;
        var path = _options.DatabasePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            Unload(Disabled, "GeoIP database path is empty");
            return;
        }

        FileInfo file;
        try
        {
            file = new FileInfo(path);
        }
        catch (Exception ex)
        {
            Unload(Corrupt, $"GeoIP database path {path} is not readable: {ex.Message}");
            return;
        }

        if (!file.Exists)
        {
            Unload(Missing, $"GeoIP database {path} is missing");
            return;
        }

        var stamp = file.LastWriteTimeUtc.Ticks ^ file.Length;
        if (!force && stamp == _stamp && _database is not null) return;
        Load(stamp);
    }

    void Load(long stamp)
    {
        var path = _options.DatabasePath;
        try
        {
            var next = _open(path);
            var old = Interlocked.Exchange(ref _database, next);
            old?.Dispose();
            _stamp = stamp;
            SetState(Loaded, $"GeoIP database loaded from {path}");
        }
        catch (Exception ex)
        {
            Unload(Corrupt, $"GeoIP database {path} could not be loaded: {ex.Message}");
        }
    }

    void Unload(string state, string message)
    {
        var old = Interlocked.Exchange(ref _database, null);
        old?.Dispose();
        _stamp = 0;
        SetState(state, message);
    }

    void SetState(string state, string message)
    {
        if (_state == state) return;
        _state = state;
        if (state == Loaded) _log.LogInformation("{Message}", message);
        else if (state == Disabled) _log.LogInformation("{Message}", message);
        else _log.LogWarning("{Message}", message);
    }

    public void Dispose()
    {
        _disposed = true;
        var old = Interlocked.Exchange(ref _database, null);
        old?.Dispose();
    }
}
