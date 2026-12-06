using System.Collections.Concurrent;
using System.Text.Json;
using ReapDeep.Analytics.Groups;
using ReapDeep.Ingestion.Capture;

namespace ReapDeep.Ingestion.Definitions;

public enum DefinitionScope : byte
{
    Event,
    EventProperty,
    PersonProperty,
    GroupType,
}

public readonly record struct DefinitionKey(long ProjectId, DefinitionScope Scope, string Name, string? Type);

public sealed record Definition(DefinitionKey Key, string? Type, string? Column);

public sealed class DefinitionTracker(ILogger<DefinitionTracker> log)
{
    public const int MaxPerProjectScope = 10_000;
    const int MaxNameLength = 200;
    static readonly long RefreshAfterMs = (long)TimeSpan.FromHours(1).TotalMilliseconds;

    sealed class Counter
    {
        public int Value;
    }

    readonly ConcurrentDictionary<DefinitionKey, long> _reported = new();
    readonly ConcurrentDictionary<(long, DefinitionScope), Counter> _counts = new();
    readonly ConcurrentQueue<Definition> _pending = new();
    readonly ConcurrentQueue<GroupSighting> _pendingGroups = new();

    public void Observe(long projectId, string eventName, Dictionary<string, JsonElement>? properties)
    {
        var now = Environment.TickCount64;
        Touch(new DefinitionKey(projectId, DefinitionScope.Event, eventName, null), default, now);
        if (properties is null) return;
        foreach (var (name, value) in properties)
        {
            Touch(new DefinitionKey(projectId, DefinitionScope.EventProperty, name, null), value, now);
            if (name is "$set" or "$set_once" && value.ValueKind == JsonValueKind.Object)
                foreach (var p in value.EnumerateObject())
                    Touch(new DefinitionKey(projectId, DefinitionScope.PersonProperty, p.Name, null), p.Value, now);
        }

        if (properties.TryGetValue(GroupRules.Property, out var groups) && groups.ValueKind == JsonValueKind.Object)
            foreach (var group in groups.EnumerateObject())
            {
                if (!GroupRules.IsValidType(group.Name) || group.Value.ValueKind != JsonValueKind.String) continue;
                var key = group.Value.GetString();
                if (!GroupRules.IsValidKey(key)) continue;
                Touch(new DefinitionKey(projectId, DefinitionScope.GroupType, group.Name, null), default, now);
                _pendingGroups.Enqueue(new GroupSighting(projectId, group.Name, key!));
            }

        if (eventName == GroupRules.IdentifyEvent &&
            properties.TryGetValue("$group_type", out var groupTypeElement) &&
            properties.TryGetValue("$group_key", out var groupKeyElement) &&
            groupTypeElement.ValueKind == JsonValueKind.String && groupKeyElement.ValueKind == JsonValueKind.String &&
            GroupRules.IsValidType(groupTypeElement.GetString()) && GroupRules.IsValidKey(groupKeyElement.GetString()))
            _pendingGroups.Enqueue(new GroupSighting(projectId, groupTypeElement.GetString()!, groupKeyElement.GetString()!));

        if (eventName == GroupRules.IdentifyEvent &&
            properties.TryGetValue("$group_type", out var groupType) &&
            groupType.ValueKind == JsonValueKind.String && GroupRules.IsValidType(groupType.GetString()))
            Touch(new DefinitionKey(projectId, DefinitionScope.GroupType, groupType.GetString()!, null), default, now);
    }

    public List<Definition> Drain(int max)
    {
        var batch = new Dictionary<DefinitionKey, Definition>(max);
        while (batch.Count < max && _pending.TryDequeue(out var d)) batch[d.Key] = d;
        return batch.Values.ToList();
    }

    public List<GroupSighting> DrainGroups(int max)
    {
        var batch = new Dictionary<(long ProjectId, string GroupType, string GroupKey), GroupSighting>(max);
        while (batch.Count < max && _pendingGroups.TryDequeue(out var d)) batch[(d.ProjectId, d.GroupType, d.GroupKey)] = d;
        return batch.Values.ToList();
    }

    public void Forget(IEnumerable<DefinitionKey> keys)
    {
        foreach (var key in keys)
            if (_reported.TryRemove(key, out _) && _counts.TryGetValue((key.ProjectId, key.Scope), out var count))
                Interlocked.Decrement(ref count.Value);
    }

    void Touch(DefinitionKey key, JsonElement value, long now)
    {
        var type = key.Scope == DefinitionScope.Event ? null : PropertyTypes.Infer(value);
        var typed = key with { Type = type };
        if (_reported.TryGetValue(typed, out var last))
        {
            if (now - last < RefreshAfterMs || !_reported.TryUpdate(typed, now, last)) return;
        }
        else if (!TryReserve(typed, now)) return;

        _pending.Enqueue(new Definition(typed, type,
            typed.Scope == DefinitionScope.EventProperty ? EventMessage.ColumnFor(typed.Name) : null));
    }

    bool TryReserve(DefinitionKey key, long now)
    {
        if (key.Name.Length is 0 or > MaxNameLength) return false;
        var count = _counts.GetOrAdd((key.ProjectId, key.Scope), _ => new Counter());
        if (Volatile.Read(ref count.Value) >= MaxPerProjectScope || !_reported.TryAdd(key, now)) return false;
        if (Interlocked.Increment(ref count.Value) == MaxPerProjectScope)
            log.LogWarning("Project {Project}: definition limit of {Limit} reached for {Scope}; new names are not recorded",
                key.ProjectId, MaxPerProjectScope, key.Scope);
        return true;
    }
}
