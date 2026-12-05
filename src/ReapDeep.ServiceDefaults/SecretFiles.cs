namespace ReapDeep.ServiceDefaults;

public static class SecretFiles
{
    const string Suffix = "_FILE";

    public static Dictionary<string, string> Resolve(IReadOnlyDictionary<string, string?> environment, Func<string, string> readFile)
    {
        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in environment)
        {
            var key = entry.Key;
            if (!key.EndsWith(Suffix, StringComparison.Ordinal)) continue;
            if (string.IsNullOrWhiteSpace(entry.Value)) continue;

            var name = key[..^Suffix.Length];
            if (environment.TryGetValue(name, out var existing) && !string.IsNullOrWhiteSpace(existing))
                throw new InvalidOperationException($"{name} and {key} are both set; set only one");

            var path = entry.Value;
            string content;
            try
            {
                content = readFile(path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException)
            {
                throw new InvalidOperationException($"{key}: cannot read {path}", ex);
            }

            var value = content.TrimEnd('\r', '\n');
            if (value.Length == 0) throw new InvalidOperationException($"{key}: {path} is empty");
            resolved[name] = value;
        }
        return resolved;
    }

    public static IReadOnlyDictionary<string, string?> Environment()
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
            values[(string)entry.Key] = entry.Value as string;
        return values;
    }

    public static Func<string, string?> Lookup(IReadOnlyDictionary<string, string?> environment, Func<string, string> readFile)
    {
        var resolved = Resolve(environment, readFile);
        return name => resolved.TryGetValue(name, out var value) ? value : environment.TryGetValue(name, out var fallback) ? fallback : null;
    }
}
