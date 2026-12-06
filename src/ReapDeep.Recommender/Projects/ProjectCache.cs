using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using ReapDeep.Recommender.Infrastructure;

namespace ReapDeep.Recommender.Projects;

public sealed record CachedProject(long Id, string DataRegion);

public sealed class ProjectCache(ProjectKeyRepository keys, RecommenderOptions options, ILogger<ProjectCache> log) : BackgroundService
{
    readonly TimeSpan _refreshInterval = options.ProjectRefreshInterval;
    readonly TimeSpan _retryInterval = options.RetryInterval;

    volatile FrozenDictionary<string, CachedProject>? _projects;
    volatile FrozenDictionary<long, string> _secrets = FrozenDictionary<long, string>.Empty;
    volatile FrozenDictionary<string, CachedProject> _serverKeys = FrozenDictionary<string, CachedProject>.Empty;

    public bool IsLoaded => _projects is not null;

    public bool TryGetProject(string publicKey, out CachedProject project)
    {
        project = null!;
        return _projects?.TryGetValue(publicKey, out project!) == true;
    }

    public bool TryGetProjectBySecret(string serverKey, out CachedProject project) =>
        _serverKeys.TryGetValue(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(serverKey))), out project!);

    public string? RecommendationSecret(long projectId) => _secrets.GetValueOrDefault(projectId);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var (rows, serverKeys) = await keys.LoadAsync(ct);
                var byId = rows.ToFrozenDictionary(r => r.Id, r => new CachedProject(r.Id, r.DataRegion));
                _serverKeys = serverKeys.ToFrozenDictionary(r => r.KeyHash, r => byId[r.ProjectId]);
                _secrets = rows.Where(r => !string.IsNullOrEmpty(r.RecommendationSecret)).ToFrozenDictionary(r => r.Id, r => r.RecommendationSecret!);
                _projects = rows.ToFrozenDictionary(r => r.PublicKey, r => byId[r.Id]);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "Failed to load projects");
            }
            await Task.Delay(IsLoaded ? _refreshInterval : _retryInterval, ct);
        }
    }
}
