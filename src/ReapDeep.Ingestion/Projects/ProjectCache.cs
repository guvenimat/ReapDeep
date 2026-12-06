using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using ReapDeep.Ingestion.Infrastructure;

namespace ReapDeep.Ingestion.Projects;

public sealed record ProjectSettings(long Id, bool AnonymizeIp, int? EventsPerSecond, bool AutocaptureEnabled, bool ReplayEnabled, int ReplaySampleRate, int RetentionDays,
    bool SensitiveDataScan, string DataRegion);

public sealed class ProjectCache(ProjectKeyRepository keys, IngestionOptions options, ILogger<ProjectCache> log) : BackgroundService
{
    volatile FrozenDictionary<string, ProjectSettings>? _projects;
    volatile FrozenDictionary<string, ProjectSettings> _serverKeys = FrozenDictionary<string, ProjectSettings>.Empty;

    public bool IsLoaded => _projects is not null;

    public bool TryGetProject(string publicKey, out ProjectSettings project)
    {
        project = null!;
        return _projects?.TryGetValue(publicKey, out project!) == true;
    }

    public bool TryGetProjectBySecret(string serverKey, out ProjectSettings project) =>
        _serverKeys.TryGetValue(HashKey(serverKey), out project!);

    public static string HashKey(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var (projects, serverKeys) = await keys.LoadAsync(ct);
                _serverKeys = serverKeys.ToFrozenDictionary(r => r.KeyHash, r => new ProjectSettings(r.Id, r.AnonymizeIp, r.IngestEventsPerSecond, r.AutocaptureEnabled, r.ReplayEnabled, r.ReplaySampleRate, r.RetentionDays, r.SensitiveDataScan, r.DataRegion));
                _projects = projects.ToFrozenDictionary(r => r.PublicKey, r => new ProjectSettings(r.Id, r.AnonymizeIp, r.IngestEventsPerSecond, r.AutocaptureEnabled, r.ReplayEnabled, r.ReplaySampleRate, r.RetentionDays, r.SensitiveDataScan, r.DataRegion));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "Failed to load projects");
            }
            await Task.Delay(IsLoaded ? options.ProjectRefreshInterval : options.RetryInterval, ct);
        }
    }
}
