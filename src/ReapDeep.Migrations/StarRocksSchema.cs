using System.Text.RegularExpressions;

namespace ReapDeep.Migrations;

public sealed record StarRocksSchemaSettings(int ReplicationNum, int Buckets)
{
    public const int DefaultReplicationNum = 1;
    public const int DefaultBuckets = 8;

    public static StarRocksSchemaSettings FromEnvironment() => From(MigrationSettings.Get);

    public static StarRocksSchemaSettings From(Func<string, string?> get) => new(
        Int(get, "ReplicationNum", DefaultReplicationNum, 1, 5),
        Int(get, "Buckets", DefaultBuckets, 1, 1024));

    static int Int(Func<string, string?> get, string key, int fallback, int min, int max)
    {
        var raw = get($"StarRocks:{key}");
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        return int.TryParse(raw.Trim(), out var value) && value >= min && value <= max
            ? value
            : throw new InvalidOperationException($"StarRocks__{key} must be an integer between {min} and {max}");
    }
}

public static partial class StarRocksSchema
{
    public static string Configure(string statement, StarRocksSchemaSettings settings)
    {
        if (!statement.TrimStart().StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase)) return statement;
        var configured = Replication().Replace(statement, m => $"{m.Groups[1].Value}{settings.ReplicationNum}{m.Groups[2].Value}");
        return Buckets().Replace(configured, "BUCKETS " + settings.Buckets);
    }

    [GeneratedRegex("(\"replication_num\"\\s*=\\s*\")[^\"]*(\")", RegexOptions.IgnoreCase)]
    private static partial Regex Replication();

    [GeneratedRegex(@"\bBUCKETS\s+\d+", RegexOptions.IgnoreCase)]
    private static partial Regex Buckets();
}
