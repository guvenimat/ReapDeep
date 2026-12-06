using System.Text.Json;
using ReapDeep.Analytics.DataQuality;
using ReapDeep.QueryApi.Ai;

namespace ReapDeep.QueryApi.DataQuality;

public static class SchemaSuggestionRules
{
    const int MaxText = 200;

    public static SchemaSuggestionsResponse Parse(JsonElement json, IReadOnlyCollection<string> events, IReadOnlyCollection<PropertyRef> properties,
        IReadOnlyCollection<SimilarEventPair> pairs, string model, bool cached)
    {
        var eventSet = events.ToHashSet(StringComparer.Ordinal);
        var propertySet = properties.Select(p => (p.Scope, p.Name)).ToHashSet();
        var pairSet = pairs.Select(p => Key(p.A, p.B)).ToHashSet(StringComparer.Ordinal);

        var descriptions = new List<SchemaSuggestionDescription>();
        if (TryArray(json, "descriptions", out var descriptionItems))
            foreach (var item in descriptionItems.EnumerateArray().Take(100))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var kind = Text(item, "kind", 20);
                var name = Text(item, "name", 200);
                var text = Text(item, "description", MaxText);
                if (kind is null || name is null || text is null) continue;
                if (kind == "event")
                {
                    if (eventSet.Contains(name))
                        descriptions.Add(new SchemaSuggestionDescription(kind, null, name, text));
                }
                else if (kind == "property")
                {
                    var scope = Text(item, "scope", 20);
                    if (scope is "event" or "person" && propertySet.Contains((scope, name)))
                        descriptions.Add(new SchemaSuggestionDescription(kind, scope, name, text));
                }
            }

        var merges = new List<SchemaSuggestionMerge>();
        if (TryArray(json, "merge_notes", out var mergeItems))
            foreach (var item in mergeItems.EnumerateArray().Take(50))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var a = Text(item, "a", 200);
                var b = Text(item, "b", 200);
                var note = Text(item, "note", MaxText);
                if (a is null || b is null || note is null || !pairSet.Contains(Key(a, b))) continue;
                merges.Add(new SchemaSuggestionMerge(a, b, note));
            }

        var sensitive = new List<SchemaSuggestionSensitiveName>();
        if (TryArray(json, "sensitive_names", out var sensitiveItems))
            foreach (var item in sensitiveItems.EnumerateArray().Take(40))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var scope = Text(item, "scope", 20);
                var name = Text(item, "name", 200);
                var reason = Text(item, "reason", MaxText);
                if (scope is not ("event" or "person") || name is null || reason is null || !propertySet.Contains((scope, name))) continue;
                sensitive.Add(new SchemaSuggestionSensitiveName(scope, name, reason));
            }

        return new SchemaSuggestionsResponse(descriptions, merges, sensitive, model, cached);
    }

    static string Key(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? a + "\n" + b : b + "\n" + a;

    static bool TryArray(JsonElement json, string name, out JsonElement value) =>
        json.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Array;

    static string? Text(JsonElement item, string name, int max)
    {
        if (!item.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
        var text = AiGateway.Truncate(value.GetString()!.Trim(), max);
        return text.Length == 0 ? null : text;
    }
}
