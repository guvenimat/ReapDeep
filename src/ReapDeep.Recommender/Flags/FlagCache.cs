using System.Collections.Frozen;
using ReapDeep.Analytics.Flags;
using ReapDeep.Recommender.Infrastructure;

namespace ReapDeep.Recommender.Flags;

public sealed record ServerFlag(string Key, string Salt, int RolloutPercentage, List<FlagVariant> Variants, List<FlagCondition> Conditions);

public sealed record FlagDefinitionsResponse(List<ServerFlag> Flags);

public sealed class FlagCohorts(FrozenDictionary<long, FrozenSet<string>> members) : IFlagCohorts
{
    public static readonly FlagCohorts Empty = new(FrozenDictionary<long, FrozenSet<string>>.Empty);

    public bool Contains(long cohortId, string distinctId) => members.TryGetValue(cohortId, out var ids) && ids.Contains(distinctId);
}

public sealed class FlagCache(FlagRepository flags, RecommenderOptions options, ILogger<FlagCache> log) : BackgroundService
{
    readonly TimeSpan _refreshInterval = options.FlagRefreshInterval;
    readonly TimeSpan _retryInterval = options.RetryInterval;

    volatile FrozenDictionary<long, CompiledFlag[]>? _flags;
    volatile FrozenDictionary<long, ServerFlag[]> _definitions = FrozenDictionary<long, ServerFlag[]>.Empty;
    volatile FlagCohorts _cohorts = FlagCohorts.Empty;

    public IFlagCohorts Cohorts => _cohorts;
    FlagRepository.VersionRecord? _version;

    public bool IsLoaded => _flags is not null;

    public IReadOnlyList<CompiledFlag> Get(long projectId) => _flags?.GetValueOrDefault(projectId) ?? [];

    public IReadOnlyList<ServerFlag> Definitions(long projectId) => _definitions.GetValueOrDefault(projectId) ?? [];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RefreshAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "Failed to refresh the feature flag cache");
            }
            await Task.Delay(IsLoaded ? _refreshInterval : _retryInterval, ct);
        }
    }

    async Task RefreshAsync(CancellationToken ct)
    {
        var version = await flags.VersionAsync(ct);
        if (IsLoaded && version == _version) return;

        var rows = await flags.EnabledAsync(ct);
        var compiled = new Dictionary<long, List<CompiledFlag>>();
        var definitions = new Dictionary<long, List<ServerFlag>>();
        foreach (var r in rows)
        {
            try
            {
                var (variants, conditions) = (FlagRules.ParseVariants(r.Variants), FlagRules.ParseConditions(r.Conditions));
                var flag = new CompiledFlag(r.Key, r.Salt, r.RolloutPercentage, variants, conditions);
                if (!compiled.TryGetValue(r.ProjectId, out var list)) compiled[r.ProjectId] = list = [];
                list.Add(flag);
                if (!definitions.TryGetValue(r.ProjectId, out var defs)) definitions[r.ProjectId] = defs = [];
                defs.Add(new ServerFlag(r.Key, r.Salt, r.RolloutPercentage, variants, conditions));
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Project {Project}: flag {Flag} could not be loaded and is served as off", r.ProjectId, r.Key);
            }
        }
        var cohortIds = compiled.Values.SelectMany(l => l).SelectMany(f => f.CohortIds).Distinct().ToArray();
        var members = cohortIds.Length == 0 ? [] : await flags.CohortMembersAsync(cohortIds, ct);
        _cohorts = new FlagCohorts(members.GroupBy(m => m.CohortId)
            .ToFrozenDictionary(g => g.Key, g => g.Select(m => m.DistinctId).ToFrozenSet(StringComparer.Ordinal)));
        _definitions = definitions.ToFrozenDictionary(p => p.Key, p => p.Value.ToArray());
        _flags = compiled.ToFrozenDictionary(p => p.Key, p => p.Value.ToArray());
        _version = version;
        log.LogInformation("Loaded {Flags} enabled feature flags in {Projects} projects", compiled.Sum(p => p.Value.Count), compiled.Count);
    }
}
