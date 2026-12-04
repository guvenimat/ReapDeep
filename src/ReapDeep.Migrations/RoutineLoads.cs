using System.Text.Json;
using System.Text.RegularExpressions;
using MySqlConnector;
using Npgsql;
using ReapDeep.Kafka;

namespace ReapDeep.Migrations;

public sealed record RoutineLoadState(string State, string Topic, string BrokerList, IReadOnlyDictionary<string, string> Custom);

public static partial class RoutineLoads
{
    public const string Database = "analytics";

    public static readonly IReadOnlyDictionary<string, string> Topics = new Dictionary<string, string>
    {
        ["events_from_kafka"] = KafkaSettings.EventsTopic,
        ["persons_from_kafka"] = KafkaSettings.PersonUpdatesTopic,
        ["person_distinct_ids_from_kafka"] = KafkaSettings.PersonDistinctIdUpdatesTopic,
    };

    public static string Configure(string createStatement, KafkaSettings kafka, string job)
    {
        var from = FromKafkaPattern().Match(createStatement);
        if (!from.Success) throw new InvalidOperationException($"Routine load {job} has no FROM KAFKA clause");
        var properties = new List<KeyValuePair<string, string>>();
        foreach (Match p in PropertyPattern().Matches(from.Groups["body"].Value))
        {
            var key = p.Groups["key"].Value;
            var value = p.Groups["value"].Value;
            if (key == "kafka_broker_list" || key.StartsWith("property.security.", StringComparison.Ordinal) ||
                key.StartsWith("property.sasl.", StringComparison.Ordinal) || key.StartsWith("property.ssl.", StringComparison.Ordinal) ||
                key == "property.group.id") continue;
            properties.Add(new(key, key == "kafka_topic" ? kafka.Topic(value) : value));
        }
        properties.InsertRange(0, kafka.RoutineLoadProperties(job));
        return createStatement[..from.Index] + "FROM KAFKA (\n" + PropertyList(properties) + "\n)";
    }

    public static string Alter(string job, KafkaSettings kafka) =>
        $"ALTER ROUTINE LOAD FOR {Database}.`{job}` FROM KAFKA (\n{PropertyList(kafka.RoutineLoadProperties(job))}\n)";

    public static bool AlreadyMatches(RoutineLoadState state, KafkaSettings kafka) =>
        state.BrokerList == kafka.StarRocksBrokerList &&
        (state.Custom.GetValueOrDefault("security.protocol") ?? KafkaSettings.Plaintext).Equals(kafka.SecurityProtocol, StringComparison.OrdinalIgnoreCase) &&
        !kafka.UsesSasl && kafka.StarRocksSslCaFile is null && kafka.TopicPrefix.Length == 0;

    public static RoutineLoadState Parse(string state, string dataSource, string custom)
    {
        using var ds = JsonDocument.Parse(dataSource);
        using var cp = JsonDocument.Parse(string.IsNullOrWhiteSpace(custom) ? "{}" : custom);
        return new RoutineLoadState(state,
            ds.RootElement.TryGetProperty("topic", out var t) ? t.GetString() ?? "" : "",
            ds.RootElement.TryGetProperty("brokerList", out var b) ? b.GetString() ?? "" : "",
            cp.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString()));
    }

    public static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    static string PropertyList(IEnumerable<KeyValuePair<string, string>> properties) =>
        string.Join(",\n", properties.Select(p => $"    {Quote(p.Key)} = {Quote(p.Value)}"));

    public static async Task SyncAsync(MySqlConnection sr, NpgsqlConnection pg, KafkaSettings kafka, IReadOnlyList<Migration> migrations, bool recreate)
    {
        var creates = migrations
            .Where(m => m.Target == MigrationCatalog.StarRocks)
            .SelectMany(m => MigrationCatalog.Statements(m.Sql))
            .Select(s => (Statement: s, Job: MigrationCatalog.RoutineLoadJob(s, Database)))
            .Where(x => x.Job is { Database: Database } && Topics.ContainsKey(x.Job.Value.Name))
            .ToDictionary(x => x.Job!.Value.Name, x => x.Statement);

        foreach (var job in Topics.Keys)
        {
            var active = await ReadAsync(sr, job, activeOnly: true);
            var inactive = active is null ? await ReadAsync(sr, job, activeOnly: false) : null;
            var hash = kafka.RoutineLoadHash(job);
            switch (Plan(job, active, inactive, await SavedHashAsync(pg, job), kafka, recreate))
            {
                case SyncAction.Create:
                    if (!creates.TryGetValue(job, out var create)) throw new InvalidOperationException($"No CREATE ROUTINE LOAD for {job} in the migrations");
                    await ExecAsync(sr, Configure(create, kafka, job));
                    await SaveAsync(pg, job, hash);
                    Console.WriteLine($"starrocks: created routine load {Database}.{job} from {kafka.Topic(Topics[job])}");
                    break;
                case SyncAction.Record:
                    await SaveAsync(pg, job, hash);
                    break;
                case SyncAction.Alter:
                    var running = active!.State is "RUNNING" or "NEED_SCHEDULE";
                    if (running) await ExecAsync(sr, $"PAUSE ROUTINE LOAD FOR {Database}.`{job}`");
                    await ExecAsync(sr, Alter(job, kafka));
                    if (running) await ExecAsync(sr, $"RESUME ROUTINE LOAD FOR {Database}.`{job}`");
                    await SaveAsync(pg, job, hash);
                    Console.WriteLine($"starrocks: routine load {Database}.{job} now connects to {kafka}{(running ? "" : $" (left {active.State})")}");
                    break;
            }
        }
    }

    public enum SyncAction { None, Create, Record, Alter }

    public static SyncAction Plan(string job, RoutineLoadState? active, RoutineLoadState? inactive, string? savedHash, KafkaSettings kafka, bool recreate)
    {
        var expectedTopic = kafka.Topic(Topics[job]);
        if (active is null)
        {
            if (inactive is not null && !recreate)
                throw new InvalidOperationException(
                    $"Routine load {Database}.{job} is {inactive.State}. Set Kafka__RecreateRoutineLoads=true to create it again; " +
                    $"it then reads '{expectedTopic}' from the beginning, so use it only for a new topic or cluster");
            return SyncAction.Create;
        }
        if (active.Topic != expectedTopic)
            throw new InvalidOperationException(
                $"Routine load {Database}.{job} reads '{active.Topic}' but the settings give '{expectedTopic}'. A routine load cannot change its topic: " +
                $"run STOP ROUTINE LOAD FOR {Database}.{job}, then the migrations with Kafka__RecreateRoutineLoads=true (it reads the new topic from the beginning)");
        if (savedHash == kafka.RoutineLoadHash(job)) return SyncAction.None;
        return savedHash is null && AlreadyMatches(active, kafka) ? SyncAction.Record : SyncAction.Alter;
    }

    static async Task<RoutineLoadState?> ReadAsync(MySqlConnection sr, string job, bool activeOnly)
    {
        await using var cmd = new MySqlCommand(
            "SELECT STATE, DATA_SOURCE_PROPERTIES, CUSTOM_PROPERTIES FROM information_schema.routine_load_jobs WHERE DB_NAME = @db AND NAME = @name" +
            (activeOnly ? " AND STATE NOT IN ('STOPPED', 'CANCELLED')" : "") + " ORDER BY CREATE_TIME DESC LIMIT 1", sr);
        cmd.Parameters.AddWithValue("@db", Database);
        cmd.Parameters.AddWithValue("@name", job);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return null;
        return Parse(reader.GetString(0), reader.IsDBNull(1) ? "{}" : reader.GetString(1), reader.IsDBNull(2) ? "{}" : reader.GetString(2));
    }

    static async Task ExecAsync(MySqlConnection sr, string sql)
    {
        await using var cmd = new MySqlCommand(sql, sr);
        await cmd.ExecuteNonQueryAsync();
    }

    static async Task<string?> SavedHashAsync(NpgsqlConnection pg, string job)
    {
        await using var cmd = new NpgsqlCommand("SELECT settings_hash FROM kafka_routine_loads WHERE job = $1", pg) { Parameters = { new() { Value = job } } };
        return await cmd.ExecuteScalarAsync() as string;
    }

    static async Task SaveAsync(NpgsqlConnection pg, string job, string hash)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO kafka_routine_loads (job, settings_hash) VALUES ($1, $2)
            ON CONFLICT (job) DO UPDATE SET settings_hash = EXCLUDED.settings_hash, updated_at = now()
            """, pg) { Parameters = { new() { Value = job }, new() { Value = hash } } };
        await cmd.ExecuteNonQueryAsync();
    }

    [GeneratedRegex(@"FROM\s+KAFKA\s*\((?<body>.*)\)\s*;?\s*$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex FromKafkaPattern();

    [GeneratedRegex("\"(?<key>[^\"]+)\"\\s*=\\s*\"(?<value>(?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex PropertyPattern();
}
