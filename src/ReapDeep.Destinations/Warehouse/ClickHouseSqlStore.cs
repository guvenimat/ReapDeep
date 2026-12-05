using System.Globalization;

namespace ReapDeep.Destinations;

public static class ClickHouseSql
{
    public static string QuoteIdentifier(string value)
    {
        if (!IsIdentifier(value)) throw new FormatException($"Invalid ClickHouse identifier: {value}");
        return "`" + value + "`";
    }

    public static bool IsIdentifier(string value) =>
        !string.IsNullOrEmpty(value) && (char.IsAsciiLetter(value[0]) || value[0] == '_') &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    public static string Qualified(string database, string table) =>
        QuoteIdentifier(database) + "." + QuoteIdentifier(table);

    public static string EventsTable(ClickHouseConfig config) => config.TablePrefix + "events";
    public static string PersonsTable(ClickHouseConfig config) => config.TablePrefix + "persons";
    public static string EventsStagingTable(ClickHouseConfig config, long destinationId) => $"{config.TablePrefix}events_staging_{destinationId}";
    public static string PersonsStagingTable(ClickHouseConfig config, long destinationId) => $"{config.TablePrefix}persons_staging_{destinationId}";

    public static string CreateEventsTable(ClickHouseConfig config)
    {
        var table = Qualified(config.Database, EventsTable(config));
        return $"""
            CREATE TABLE IF NOT EXISTS {table} (
                `project_id` Int64,
                `event` String,
                `event_id` String,
                `timestamp` DateTime64(6, 'UTC'),
                `distinct_id` String,
                `person` String,
                `session_id` Nullable(String),
                `ip` Nullable(String),
                `lib` Nullable(String),
                `lib_version` Nullable(String),
                `item_id` Nullable(String),
                `properties` Nullable(String)
            )
            ENGINE = MergeTree
            PARTITION BY (`project_id`, toYYYYMMDD(`timestamp`))
            ORDER BY (`project_id`, `timestamp`, `event_id`)
            SETTINGS index_granularity = 8192
            """;
    }

    public static string CreatePersonsTable(ClickHouseConfig config)
    {
        var table = Qualified(config.Database, PersonsTable(config));
        return $"""
            CREATE TABLE IF NOT EXISTS {table} (
                `project_id` Int64,
                `person_id` String,
                `is_identified` Bool,
                `properties` String,
                `created_at` DateTime64(6, 'UTC'),
                `updated_at` DateTime64(6, 'UTC'),
                `distinct_ids` Array(String)
            )
            ENGINE = MergeTree
            PARTITION BY `project_id`
            ORDER BY (`project_id`, `person_id`)
            SETTINGS index_granularity = 8192
            """;
    }

    public static string CreateStagingTable(ClickHouseConfig config, string staging, string target) =>
        $"CREATE TABLE IF NOT EXISTS {Qualified(config.Database, staging)} AS {Qualified(config.Database, target)}";

    public static string InsertJsonEachRow(ClickHouseConfig config, string table) =>
        $"INSERT INTO {Qualified(config.Database, table)} FORMAT JSONEachRow";

    public static string Truncate(ClickHouseConfig config, string table) =>
        $"TRUNCATE TABLE {Qualified(config.Database, table)}";

    public static string ReplaceEventsPartition(ClickHouseConfig config, string source, long projectId, DateOnly day) =>
        $"ALTER TABLE {Qualified(config.Database, EventsTable(config))} REPLACE PARTITION {EventsPartition(projectId, day)} FROM {Qualified(config.Database, source)}";

    public static string DropEventsPartition(ClickHouseConfig config, long projectId, DateOnly day) =>
        $"ALTER TABLE {Qualified(config.Database, EventsTable(config))} DROP PARTITION {EventsPartition(projectId, day)}";

    public static string ReplacePersonsPartition(ClickHouseConfig config, string source, long projectId) =>
        $"ALTER TABLE {Qualified(config.Database, PersonsTable(config))} REPLACE PARTITION tuple({projectId}) FROM {Qualified(config.Database, source)}";

    public static string DropPersonsPartition(ClickHouseConfig config, long projectId) =>
        $"ALTER TABLE {Qualified(config.Database, PersonsTable(config))} DROP PARTITION tuple({projectId})";

    public static string DropStagingEventsPartition(ClickHouseConfig config, string staging, long projectId, DateOnly day) =>
        $"ALTER TABLE {Qualified(config.Database, staging)} DROP PARTITION {EventsPartition(projectId, day)}";

    public static string DropStagingPersonsPartition(ClickHouseConfig config, string staging, long projectId) =>
        $"ALTER TABLE {Qualified(config.Database, staging)} DROP PARTITION tuple({projectId})";

    public static string SelectOne() => "SELECT 1";

    public static string ExistsDatabase(string database) => $"EXISTS DATABASE {QuoteIdentifier(database)}";

    static string EventsPartition(long projectId, DateOnly day) =>
        $"tuple({projectId.ToString(System.Globalization.CultureInfo.InvariantCulture)}, {day:yyyyMMdd})";
}
