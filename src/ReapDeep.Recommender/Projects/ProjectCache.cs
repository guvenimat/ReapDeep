using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using ReapDeep.Recommender.Infrastructure;

namespace ReapDeep.Recommender.Projects;

public sealed class ProjectCache(ProjectKeyRepository keys, RecommenderOptions options, ILogger<ProjectCache> log) : BackgroundService
{
    readonly TimeSpan _refreshInterval = options.ProjectRefreshInterval;
    readonly TimeSpan _retryInterval = options.RetryInterval;

    volatile FrozenDictionary<string, long>? _projects;
    volatile FrozenDictionary<long, string> _secrets = FrozenDictionary<long, string>.Empty;
    volatile FrozenDictionary<string, long> _serverKeys = FrozenDictionary<string, long>.Empty;

    public bool IsLoaded => _projects is not null;

    public bool TryGetProjectId(string publicKey, out long projectId)
    {
        projectId = 0;
        return _projects?.TryGetValue(publicKey, out projectId) == true;
    }

    public bool TryGetProjectIdBySecret(string serverKey, out long projectId) =>
        _serverKeys.TryGetValue(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(serverKey))), out projectId);

    public string? RecommendationSecret(long projectId) => _secrets.GetValueOrDefault(projectId);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var (rows, serverKeys) = await keys.LoadAsync(ct);
                _serverKeys = serverKeys.ToFrozenDictionary(r => r.KeyHash, r => r.ProjectId);
                _secrets = rows.Where(r => !string.IsNullOrEmpty(r.RecommendationSecret)).ToFrozenDictionary(r => r.Id, r => r.RecommendationSecret!);
                _projects = rows.ToFrozenDictionary(r => r.PublicKey, r => r.Id);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "Failed to load projects");
            }
            await Task.Delay(IsLoaded ? _refreshInterval : _retryInterval, ct);
        }
    }
}
