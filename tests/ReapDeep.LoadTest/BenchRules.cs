using System.Globalization;

namespace ReapDeep.LoadTest;

static class ScenarioSelection
{
    public static HashSet<string> Parse(string? value)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(value)) return set;
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            set.Add(part);
        return set;
    }

    public static bool Includes(string? filter, string family, string id)
    {
        var set = Parse(filter);
        return set.Count == 0 || set.Contains(family) || set.Contains(id);
    }
}

static class RetryAfter
{
    public static int Seconds(string? value, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(value)) return 1;
        var text = value.Trim();
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)) return Math.Clamp(seconds, 1, 65);
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
            return Math.Clamp((int)Math.Ceiling((when.UtcDateTime - now).TotalSeconds), 1, 65);
        return 1;
    }
}
