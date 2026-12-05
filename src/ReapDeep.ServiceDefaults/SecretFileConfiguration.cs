using Microsoft.Extensions.Configuration;

namespace ReapDeep.ServiceDefaults;

public static class SecretFileConfiguration
{
    public static IConfigurationBuilder AddSecretFiles(this IConfigurationBuilder builder) =>
        builder.AddSecretFiles(SecretFiles.Environment(), File.ReadAllText);

    public static IConfigurationBuilder AddSecretFiles(this IConfigurationBuilder builder, IReadOnlyDictionary<string, string?> environment,
        Func<string, string> readFile)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in SecretFiles.Resolve(environment, readFile))
            values[entry.Key.Replace("__", ":", StringComparison.Ordinal)] = entry.Value;
        return builder.AddInMemoryCollection(values);
    }
}
