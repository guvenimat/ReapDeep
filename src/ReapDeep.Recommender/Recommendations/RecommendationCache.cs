using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Text.Json;
using ReapDeep.Recommender.Infrastructure;

namespace ReapDeep.Recommender.Recommendations;

public sealed class RecommendationCache(CatalogRepository catalog, RecommenderOptions options, ILogger<RecommendationCache> log) : BackgroundService
{
    readonly TimeSpan _refreshInterval = options.RefreshInterval;
    readonly TimeSpan _retryInterval = options.RetryInterval;

    readonly ConcurrentDictionary<long, (CatalogRepository.VersionRecord Version, CatalogSnapshot Snapshot)> _projects = new();

    public bool IsLoaded { get; private set; }

    public CatalogSnapshot Get(long projectId) => _projects.TryGetValue(projectId, out var p) ? p.Snapshot : CatalogSnapshot.Empty;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RefreshAsync(ct);
                IsLoaded = true;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "Failed to refresh the recommendation cache");
            }
            await Task.Delay(IsLoaded ? _refreshInterval : _retryInterval, ct);
        }
    }

    async Task RefreshAsync(CancellationToken ct)
    {
        var versions = await catalog.VersionsAsync(ct);

        foreach (var v in versions)
        {
            if (_projects.TryGetValue(v.ProjectId, out var current) && current.Version == v) continue;
            if (v.Items == 0)
            {
                _projects[v.ProjectId] = (v, CatalogSnapshot.Empty);
                continue;
            }
            var snapshot = await LoadAsync(v.ProjectId, ct);
            _projects[v.ProjectId] = (v, snapshot);
            log.LogInformation("Project {Project}: loaded {Items} items and their recommendations", v.ProjectId, snapshot.ItemCount);
        }
        foreach (var gone in _projects.Keys.Except(versions.Select(v => v.ProjectId)).ToList()) _projects.TryRemove(gone, out _);
    }

    async Task<CatalogSnapshot> LoadAsync(long projectId, CancellationToken ct)
    {
        var items = (await catalog.ItemsAsync(projectId, ct))
            .ToFrozenDictionary(i => i.ItemId, i => new CatalogItem(i.ItemId, i.Title, i.Category, i.Price, i.Currency, i.InStock, i.Url, i.ImageUrl));
        var lists = await catalog.ListsAsync(projectId, ct);

        var global = lists.Where(l => l.SourceItemId == "").ToFrozenDictionary(l => l.Model, l => Parse(l.RecommendedItems));
        var similar = lists.Where(l => l.SourceItemId != "").GroupBy(l => l.Model)
            .ToFrozenDictionary(g => g.Key, g => g.ToFrozenDictionary(l => l.SourceItemId, l => Parse(l.RecommendedItems)));
        return new CatalogSnapshot(items, global, similar);
    }

    static Candidate[] Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray()
            .Select(e => new Candidate(e.GetProperty("item_id").GetString()!, e.GetProperty("score").GetDouble()))
            .ToArray();
    }
}
