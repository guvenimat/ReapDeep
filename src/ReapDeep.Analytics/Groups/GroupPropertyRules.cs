using System.Text.Json.Nodes;
using ReapDeep.Analytics.Sql;

namespace ReapDeep.Analytics.Groups;

public sealed record GroupPropertyChange(string PropertiesJson, string TimesJson, bool Changed);

public static class GroupPropertyRules
{
    public static GroupPropertyChange Apply(string? propertiesJson, string? timesJson, string? setJson, string? setOnceJson,
        string? unsetJson, long eventMicros)
    {
        var properties = Object(propertiesJson);
        var times = Object(timesJson);
        var changed = false;

        foreach (var (key, value) in Object(setOnceJson))
        {
            if (!ColumnMapper.IsValid(key) || properties.ContainsKey(key) || eventMicros < Time(times, key)) continue;
            properties[key] = value?.DeepClone();
            times[key] = eventMicros;
            changed = true;
        }

        foreach (var (key, value) in Object(setJson))
        {
            if (!ColumnMapper.IsValid(key) || eventMicros < Time(times, key)) continue;
            properties[key] = value?.DeepClone();
            times[key] = eventMicros;
            changed = true;
        }

        foreach (var key in Unset(unsetJson))
        {
            if (!ColumnMapper.IsValid(key) || eventMicros < Time(times, key)) continue;
            properties.Remove(key);
            times[key] = eventMicros;
            changed = true;
        }

        return new GroupPropertyChange(properties.ToJsonString(), times.ToJsonString(), changed);
    }

    static JsonObject Object(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new JsonObject();
        try
        {
            return JsonNode.Parse(json) as JsonObject ?? new JsonObject();
        }
        catch (System.Text.Json.JsonException)
        {
            return new JsonObject();
        }
    }

    static IEnumerable<string> Unset(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) yield break;
        JsonArray? array;
        try
        {
            array = JsonNode.Parse(json) as JsonArray;
        }
        catch (System.Text.Json.JsonException)
        {
            yield break;
        }
        if (array is null) yield break;
        foreach (var value in array)
        {
            if (value is JsonValue item && item.TryGetValue<string>(out var key) && !string.IsNullOrEmpty(key)) yield return key;
        }
    }

    static long Time(JsonObject times, string key)
    {
        if (!times.TryGetPropertyValue(key, out var value) || value is not JsonValue item) return long.MinValue;
        return item.TryGetValue<long>(out var time) ? time : long.MinValue;
    }
}
