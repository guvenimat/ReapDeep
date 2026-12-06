using System.Collections.Concurrent;
using System.Text.Json;
using ReapDeep.Analytics.Privacy;
using ReapDeep.Ingestion.Definitions;

namespace ReapDeep.Ingestion.Privacy;

public readonly record struct SensitiveKey(long ProjectId, string Scope, string Property, string Kind);

public sealed record SensitiveFinding(long ProjectId, string Scope, string Property, string Kind, string Event);

public sealed class SensitiveDataTracker(ILogger<SensitiveDataTracker> log)
{
    const int MaxPropertyLength = 200;
    const int MaxValuesPerEvent = 50;
    static readonly long RefreshAfterMs = (long)TimeSpan.FromHours(1).TotalMilliseconds;

    sealed class Counter
    {
        public int Value;
    }

    readonly ConcurrentDictionary<SensitiveKey, long> _reported = new();
    readonly ConcurrentDictionary<(long ProjectId, string Scope), Counter> _counts = new();
    readonly ConcurrentQueue<SensitiveFinding> _pending = new();

    public Func<long> Clock { get; init; } = static () => Environment.TickCount64;

    public void Observe(long projectId, string eventName, Dictionary<string, JsonElement>? properties)
    {
        if (properties is null) return;
        var now = Clock();
        var inspected = 0;
        foreach (var (name, value) in properties)
        {
            if (inspected >= MaxValuesPerEvent) break;
            if (Skip(name)) continue;
            if (value.ValueKind == JsonValueKind.String && inspected++ < MaxValuesPerEvent)
                Add(projectId, "event", name, value.GetString(), eventName, now);
            if (name is not ("$set" or "$set_once") || value.ValueKind != JsonValueKind.Object) continue;
            foreach (var property in value.EnumerateObject())
            {
                if (inspected >= MaxValuesPerEvent) break;
                if (Skip(property.Name) || property.Value.ValueKind != JsonValueKind.String) continue;
                inspected++;
                Add(projectId, "person", property.Name, property.Value.GetString(), eventName, now);
            }
        }
    }

    public List<SensitiveFinding> Drain(int max)
    {
        var batch = new Dictionary<SensitiveKey, SensitiveFinding>(max);
        while (batch.Count < max && _pending.TryDequeue(out var finding))
            batch[Key(finding)] = finding;
        return [.. batch.Values];
    }

    public void Forget(IEnumerable<SensitiveFinding> findings)
    {
        foreach (var finding in findings)
            if (_reported.TryRemove(Key(finding), out _) && _counts.TryGetValue((finding.ProjectId, finding.Scope), out var count))
                Interlocked.Decrement(ref count.Value);
    }

    void Add(long projectId, string scope, string property, string? value, string eventName, long now)
    {
        if (value is null || property.Length is 0 or > MaxPropertyLength) return;
        if (SensitiveDataRules.Classify(value) is not { } kind) return;
        var finding = new SensitiveFinding(projectId, scope, property, SensitiveDataRules.KindName(kind), eventName);
        var key = Key(finding);
        if (_reported.TryGetValue(key, out var last))
        {
            if (now - last < RefreshAfterMs || !_reported.TryUpdate(key, now, last)) return;
        }
        else if (!TryReserve(projectId, scope, key, now)) return;
        _pending.Enqueue(finding);
    }

    bool TryReserve(long projectId, string scope, SensitiveKey key, long now)
    {
        var count = _counts.GetOrAdd((projectId, scope), _ => new Counter());
        if (Volatile.Read(ref count.Value) >= DefinitionTracker.MaxPerProjectScope || !_reported.TryAdd(key, now)) return false;
        if (Interlocked.Increment(ref count.Value) == DefinitionTracker.MaxPerProjectScope)
            log.LogWarning("Project {Project}: sensitive data scan limit of {Limit} reached for {Scope}; new property names are not checked",
                projectId, DefinitionTracker.MaxPerProjectScope, scope);
        return true;
    }

    static SensitiveKey Key(SensitiveFinding finding) => new(finding.ProjectId, finding.Scope, finding.Property, finding.Kind);

    static bool Skip(string name) =>
        name is "$ip" or "$groups" || name.StartsWith("$feature_flag", StringComparison.Ordinal) || name.StartsWith("$lib", StringComparison.Ordinal);
}
