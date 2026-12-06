using System.Text.Json;

namespace ReapDeep.QueryApi.Ai;

public static class AiQueryRules
{
    public static List<string> UnknownNames(string kind, JsonElement query, IReadOnlyCollection<string> events,
        IReadOnlyCollection<string> actions, IReadOnlyCollection<string> eventProperties, IReadOnlyCollection<string> personProperties)
    {
        var knownEvents = events.ToHashSet(StringComparer.Ordinal);
        var knownActions = actions.ToHashSet(StringComparer.Ordinal);
        var eventProps = eventProperties.ToHashSet(StringComparer.Ordinal);
        var personProps = personProperties.ToHashSet(StringComparer.Ordinal);
        var unknown = kind switch
        {
            "trends" => UnknownSeries(query, knownEvents, knownActions),
            "funnels" => UnknownSteps(query, knownEvents, knownActions),
            "retention" => UnknownRetention(query, knownEvents, knownActions),
            _ => ["(unsupported kind)"],
        };
        unknown.AddRange(UnknownProperties(query, eventProps, personProps));
        return unknown;
    }

    static List<string> UnknownRetention(JsonElement query, HashSet<string> events, HashSet<string> actions)
    {
        var unknown = new List<string>();
        Check("start_event", "start_action");
        Check("return_event", "return_action");
        return unknown;

        void Check(string eventField, string actionField)
        {
            if (query.TryGetProperty(actionField, out var action) && action.ValueKind == JsonValueKind.String)
            {
                if (!actions.Contains(action.GetString()!)) unknown.Add(action.GetString()!);
                return;
            }
            if (query.TryGetProperty(eventField, out var value) && value.ValueKind == JsonValueKind.String
                && !events.Contains(value.GetString()!))
                unknown.Add(value.GetString()!);
        }
    }

    static List<string> UnknownSeries(JsonElement query, HashSet<string> events, HashSet<string> actions) =>
        query.TryGetProperty("series", out var s) && s.ValueKind == JsonValueKind.Array
            ? s.EnumerateArray().SelectMany(i => Unknown(i, events, actions)).ToList()
            : ["(no series)"];

    static List<string> UnknownSteps(JsonElement query, HashSet<string> events, HashSet<string> actions) =>
        query.TryGetProperty("steps", out var s) && s.ValueKind == JsonValueKind.Array
            ? s.EnumerateArray().SelectMany(i => Unknown(i, events, actions)).ToList()
            : ["(no steps)"];

    static IEnumerable<string> Unknown(JsonElement item, HashSet<string> events, HashSet<string> actions)
    {
        if (item.ValueKind != JsonValueKind.Object) return ["(invalid item)"];
        if (item.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String)
            return actions.Contains(a.GetString()!) ? [] : [a.GetString()!];
        return item.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.String && events.Contains(e.GetString()!)
            ? []
            : [e.ValueKind == JsonValueKind.String ? e.GetString()! : "(missing event)"];
    }

    static IEnumerable<string> UnknownProperties(JsonElement query, HashSet<string> eventProps, HashSet<string> personProps)
    {
        var refs = new List<JsonElement>();
        if (query.TryGetProperty("filters", out var f) && f.ValueKind == JsonValueKind.Array) refs.AddRange(f.EnumerateArray());
        if (query.TryGetProperty("breakdown", out var b) && b.ValueKind == JsonValueKind.Object) refs.Add(b);
        if (query.TryGetProperty("series", out var s) && s.ValueKind == JsonValueKind.Array) refs.AddRange(s.EnumerateArray());
        foreach (var r in refs)
        {
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("property", out var p) || p.ValueKind != JsonValueKind.String) continue;
            var name = p.GetString()!;
            var person = r.TryGetProperty("scope", out var scope) && scope.ValueKind == JsonValueKind.String && scope.GetString() == "person";
            if (!(person ? personProps : eventProps).Contains(name)) yield return name;
        }
    }
}
