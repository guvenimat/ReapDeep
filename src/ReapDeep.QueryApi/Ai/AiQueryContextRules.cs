using System.Text;
using System.Text.Json;
using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Ai;

public static class AiQueryContextRules
{
    public const int MaxQueryBytes = 8192;
    public const int MaxHistoryItems = 5;
    public const int MaxHistoryLength = 500;

    public static string Kind(string? kind) =>
        kind is "trends" or "funnels"
            ? kind
            : throw new ValidationException(AiErrors.InvalidContext("kind must be trends or funnels"));

    public static JsonElement Query(JsonElement? query)
    {
        Ensure.That(query is { } value && value.ValueKind == JsonValueKind.Object, AiErrors.InvalidContext("query must be the previous analysis request object"));
        var raw = query!.Value.GetRawText();
        Ensure.That(Encoding.UTF8.GetByteCount(raw) <= MaxQueryBytes, AiErrors.ContextTooLarge);
        return query.Value;
    }

    public static List<string> History(IEnumerable<string?>? history)
    {
        var items = history?.ToList() ?? [];
        Ensure.That(items.Count <= MaxHistoryItems, AiErrors.InvalidContext($"history must contain at most {MaxHistoryItems} questions"));
        var clean = new List<string>(items.Count);
        foreach (var item in items)
        {
            var text = new string((item ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
            Ensure.That(text.Length is >= 1 and <= MaxHistoryLength, AiErrors.InvalidContext($"history questions must be 1-{MaxHistoryLength} characters"));
            clean.Add(text);
        }
        return clean;
    }
}
