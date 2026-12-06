namespace ReapDeep.Analytics.DataQuality;

public sealed record SimilarEventPair(string A, string B, string Reason)
{
    public static readonly string SameNormalizedName = "same_normalized_name";
    public static readonly string SimilarSpelling = "similar_spelling";
    public static readonly string Synonym = "synonym";
}

public sealed record TypeConflict(string Scope, string Name, List<string> Types, string? PropertyType);

public static class SchemaRules
{
    public const int MaxSimilarPairs = 50;
    public const int MinSpellingLength = 6;
    public const int MaxSpellingDistance = 2;

    static readonly string[][] Synonyms =
    [
        ["purchase", "order_completed", "order_placed", "checkout_completed", "purchased"],
        ["signup", "sign_up", "register", "registration", "account_created"],
        ["login", "log_in", "sign_in", "signed_in"],
        ["add_to_cart", "added_to_cart", "cart_add"],
        ["page_view", "pageview"],
        ["search", "searched", "search_performed"],
    ];

    static readonly Dictionary<string, string> SynonymOf = BuildSynonyms();

    static Dictionary<string, string> BuildSynonyms()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in Synonyms)
            foreach (var name in group)
                map[Normalize(name)] = Normalize(group[0]);
        return map;
    }

    public static string Normalize(string name) =>
        new([.. name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    public static List<SimilarEventPair> FindSimilarEvents(IEnumerable<string> names, int maxPairs = MaxSimilarPairs)
    {
        var list = names.Where(n => n.Length > 0 && n[0] != '$').Distinct(StringComparer.Ordinal).ToList();
        var normalized = list.ToDictionary(n => n, Normalize, StringComparer.Ordinal);
        var pairs = new Dictionary<(string, string), SimilarEventPair>();

        foreach (var group in list.GroupBy(n => normalized[n], StringComparer.Ordinal).Where(g => g.Key.Length > 0))
        {
            var members = group.OrderBy(n => n, StringComparer.Ordinal).ToList();
            for (var i = 0; i < members.Count; i++)
                for (var j = i + 1; j < members.Count; j++)
                    Add(pairs, members[i], members[j], SimilarEventPair.SameNormalizedName);
        }

        foreach (var group in list.GroupBy(n => SynonymOf.GetValueOrDefault(normalized[n])).Where(g => g.Key is not null))
        {
            var members = group.OrderBy(n => n, StringComparer.Ordinal).ToList();
            for (var i = 0; i < members.Count; i++)
                for (var j = i + 1; j < members.Count; j++)
                    Add(pairs, members[i], members[j], SimilarEventPair.Synonym);
        }

        for (var i = 0; i < list.Count; i++)
        {
            var a = list[i];
            if (normalized[a].Length < MinSpellingLength) continue;
            for (var j = i + 1; j < list.Count; j++)
            {
                var b = list[j];
                var na = normalized[a];
                var nb = normalized[b];
                if (nb.Length < MinSpellingLength || Math.Abs(na.Length - nb.Length) > MaxSpellingDistance) continue;
                if (DamerauLevenshtein(na, nb) <= MaxSpellingDistance)
                    Add(pairs, a, b, SimilarEventPair.SimilarSpelling);
            }
        }

        return [.. pairs.Values
            .OrderBy(p => p.A, StringComparer.Ordinal)
            .ThenBy(p => p.B, StringComparer.Ordinal)
            .Take(Math.Max(0, maxPairs))];
    }

    public static List<TypeConflict> FindTypeConflicts(IEnumerable<TypeConflict> conflicts, int max = 100) =>
        [.. conflicts
            .Where(c => c.Types.Count > 1)
            .OrderBy(c => c.Scope, StringComparer.Ordinal)
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .Take(Math.Max(0, max))];

    static void Add(Dictionary<(string, string), SimilarEventPair> pairs, string a, string b, string reason)
    {
        if (string.Equals(a, b, StringComparison.Ordinal)) return;
        var key = string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);
        pairs.TryAdd(key, new SimilarEventPair(key.Item1, key.Item2, reason));
    }

    public static int DamerauLevenshtein(string a, string b)
    {
        var max = a.Length + b.Length;
        if (max == 0) return 0;
        var d = new int[a.Length + 2, b.Length + 2];
        d[0, 0] = max;
        for (var i = 0; i <= a.Length; i++)
        {
            d[i + 1, 0] = max;
            d[i + 1, 1] = i;
        }
        for (var j = 0; j <= b.Length; j++)
        {
            d[0, j + 1] = max;
            d[1, j + 1] = j;
        }
        var last = new Dictionary<char, int>();
        for (var i = 1; i <= a.Length; i++)
        {
            var lastMatch = 0;
            for (var j = 1; j <= b.Length; j++)
            {
                var i1 = last.GetValueOrDefault(b[j - 1]);
                var j1 = lastMatch;
                var cost = 1;
                if (a[i - 1] == b[j - 1])
                {
                    cost = 0;
                    lastMatch = j;
                }
                d[i + 1, j + 1] = Math.Min(
                    Math.Min(d[i, j] + cost, d[i + 1, j] + 1),
                    Math.Min(d[i, j + 1] + 1, d[i1, j1] + (i - i1 - 1) + 1 + (j - j1 - 1)));
            }
            last[a[i - 1]] = i;
        }
        return d[a.Length + 1, b.Length + 1];
    }

}
