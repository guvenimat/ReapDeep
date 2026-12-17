using System.Globalization;
using System.Text.Json;

namespace ReapDeep.AiEval;

public static class QueryEvalScorer
{
    public static EvalResult Score(EvalCase evalCase, JsonElement aiQueryResponse)
    {
        var expected = evalCase.Expected;
        var fields = new List<EvalFieldResult>();
        if (expected.HttpStatus is { } status)
        {
            var actual = aiQueryResponse.ValueKind == JsonValueKind.Object
                && aiQueryResponse.TryGetProperty("http_status", out var value)
                && value.ValueKind == JsonValueKind.Number
                ? value.GetInt32()
                : (int?)null;
            fields.Add(new EvalFieldResult("http_status", actual == status, status.ToString(CultureInfo.InvariantCulture),
                actual?.ToString(CultureInfo.InvariantCulture)));
            return new EvalResult(evalCase.Id, fields.All(f => f.Passed), fields);
        }

        var query = aiQueryResponse.ValueKind == JsonValueKind.Object
            && aiQueryResponse.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.Object
            ? q
            : default;
        var kind = aiQueryResponse.ValueKind == JsonValueKind.Object && aiQueryResponse.TryGetProperty("kind", out var k)
            && k.ValueKind == JsonValueKind.String
            ? k.GetString() ?? ""
            : "";

        if (expected.Kind is not null) Add(fields, "kind", expected.Kind, kind, expected.Kind == kind);
        if (expected.Events is not null)
        {
            var actualEvents = Events(kind, query);
            var match = (expected.Kind ?? kind) == "funnels"
                ? expected.Events.SequenceEqual(actualEvents, StringComparer.Ordinal)
                : expected.Events.ToHashSet(StringComparer.Ordinal).SetEquals(actualEvents);
            Add(fields, "events", string.Join(", ", expected.Events), string.Join(", ", actualEvents), match);
        }
        if (expected.Interval is not null)
        {
            var actualInterval = PropertyString(query, "interval") ?? ((expected.Kind ?? kind) == "trends" ? "day" : "");
            Add(fields, "interval", expected.Interval, actualInterval, expected.Interval == actualInterval);
        }
        if (expected.Breakdown is not null)
        {
            var actual = Breakdown(query);
            var intended = expected.Breakdown;
            var match = actual is { } found
                && NormalizeScope(intended.Scope) == NormalizeScope(found.Scope)
                && intended.Property == found.Property;
            Add(fields, "breakdown", $"{NormalizeScope(intended.Scope)}:{intended.Property}",
                actual is { } value ? $"{NormalizeScope(value.Scope)}:{value.Property}" : null, match);
        }
        if (expected.Filters is not null)
        {
            var actual = Filters(query);
            var intended = expected.Filters.Select(NormalizeFilter).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var got = actual.OrderBy(x => x, StringComparer.Ordinal).ToList();
            Add(fields, "filters", string.Join(" | ", intended), string.Join(" | ", got), intended.SequenceEqual(got, StringComparer.Ordinal));
        }
        if (expected.Compare is not null)
        {
            var actual = query.ValueKind == JsonValueKind.Object && query.TryGetProperty("compare", out var c) && c.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? c.GetBoolean()
                : false;
            Add(fields, "compare", expected.Compare.Value.ToString().ToLowerInvariant(), actual.ToString().ToLowerInvariant(), actual == expected.Compare.Value);
        }
        if (expected.Metric is not null)
        {
            var actual = Metric(kind, query);
            Add(fields, "metric", expected.Metric, actual, expected.Metric == actual);
        }
        if (expected.DateRangeDays is not null)
        {
            var actual = DateRangeDays(query);
            Add(fields, "date_range_days", expected.DateRangeDays.Value.ToString(CultureInfo.InvariantCulture),
                actual?.ToString(CultureInfo.InvariantCulture), actual == expected.DateRangeDays);
        }
        return new EvalResult(evalCase.Id, fields.All(f => f.Passed), fields);
    }

    static void Add(List<EvalFieldResult> fields, string name, string? expected, string? actual, bool passed) =>
        fields.Add(new EvalFieldResult(name, passed, expected, actual));

    static string? PropertyString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    static List<string> Events(string kind, JsonElement query)
    {
        var list = new List<string>();
        if (query.ValueKind != JsonValueKind.Object) return list;
        var name = kind == "funnels" ? "steps" : "series";
        if (!query.TryGetProperty(name, out var items) || items.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in items.EnumerateArray())
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("event", out var ev) && ev.ValueKind == JsonValueKind.String)
                list.Add(ev.GetString()!);
        return list;
    }

    static (string? Scope, string? Property)? Breakdown(JsonElement query)
    {
        if (query.ValueKind != JsonValueKind.Object || !query.TryGetProperty("breakdown", out var breakdown) || breakdown.ValueKind != JsonValueKind.Object)
            return null;
        return (PropertyString(breakdown, "scope"), PropertyString(breakdown, "property"));
    }

    static List<string> Filters(JsonElement query)
    {
        var filters = new List<string>();
        if (query.ValueKind != JsonValueKind.Object || !query.TryGetProperty("filters", out var items) || items.ValueKind != JsonValueKind.Array)
            return filters;
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var scope = PropertyString(item, "scope") ?? "event";
            var property = PropertyString(item, "property") ?? "";
            var op = PropertyString(item, "op") ?? "";
            var value = item.TryGetProperty("value", out var v) ? Value(v) : "";
            filters.Add($"{scope}:{property}:{op}:{value}");
        }
        return filters;
    }

    static string NormalizeFilter(EvalFilter filter)
    {
        var scope = NormalizeScope(filter.Scope);
        var value = filter.Value is { } v ? Value(v) : "";
        return $"{scope}:{filter.Property}:{filter.Operator}:{value}";
    }

    static string NormalizeScope(string? scope) => string.IsNullOrWhiteSpace(scope) ? "event" : scope;

    static string Value(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "",
        JsonValueKind.Number => value.GetDouble().ToString("R", CultureInfo.InvariantCulture),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "",
        _ => value.GetRawText(),
    };

    static string Metric(string kind, JsonElement query)
    {
        if (kind != "trends" || query.ValueKind != JsonValueKind.Object || !query.TryGetProperty("series", out var series)
            || series.ValueKind != JsonValueKind.Array || series.GetArrayLength() == 0)
            return "";
        var first = series[0];
        return first.ValueKind == JsonValueKind.Object ? PropertyString(first, "metric") ?? "total" : "";
    }

    static int? DateRangeDays(JsonElement query)
    {
        var from = PropertyString(query, "date_from");
        var to = PropertyString(query, "date_to");
        if (!TryDate(from, out var start) || !TryDate(to, out var end) || end < start) return null;
        return end.DayNumber - start.DayNumber + 1;
    }

    static bool TryDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value is { Length: >= 10 } ? value[..10] : value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}
