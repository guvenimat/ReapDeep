using System.Buffers;
using System.Text.Json;
using ReapDeep.Analytics.Groups;

namespace ReapDeep.Ingestion.Capture;

public static class GroupProperties
{
    public static CaptureEvent Normalize(CaptureEvent e) => e with { Properties = Normalize(e.Properties) };

    public static Dictionary<string, JsonElement>? Normalize(Dictionary<string, JsonElement>? properties)
    {
        if (properties is null || !properties.TryGetValue(GroupRules.Property, out var raw)) return properties;

        var normalized = new Dictionary<string, JsonElement>(properties);
        if (raw.ValueKind != JsonValueKind.Object)
        {
            normalized.Remove(GroupRules.Property);
            return normalized;
        }

        var groups = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in raw.EnumerateObject())
        {
            if (groups.Count == GroupRules.DefaultMaxTypes) break;
            if (!GroupRules.IsValidType(entry.Name) || entry.Value.ValueKind != JsonValueKind.String) continue;
            var key = entry.Value.GetString();
            if (!GroupRules.IsValidKey(key)) continue;
            groups[entry.Name] = key!;
        }

        if (groups.Count == 0) normalized.Remove(GroupRules.Property);
        else normalized[GroupRules.Property] = ToElement(groups);
        return normalized;
    }

    public static IReadOnlyList<string> Types(Dictionary<string, JsonElement>? properties)
    {
        if (properties is null || !properties.TryGetValue(GroupRules.Property, out var raw) || raw.ValueKind != JsonValueKind.Object)
            return [];
        return [.. raw.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).Select(p => p.Name).Where(GroupRules.IsValidType)];
    }

    static JsonElement ToElement(Dictionary<string, string> groups)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (name, key) in groups) writer.WriteString(name, key);
            writer.WriteEndObject();
        }
        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }
}
