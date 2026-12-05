namespace ReapDeep.Destinations;

public static class BigQueryTables
{
    public static string EventsTable(BigQueryConfig config) => config.TablePrefix + "events";
    public static string PersonsTable(BigQueryConfig config) => config.TablePrefix + "persons";
    public static string EventsStagingTable(BigQueryConfig config, long destinationId) => $"{config.TablePrefix}events_staging_{destinationId}";
    public static string PersonsStagingTable(BigQueryConfig config, long destinationId) => $"{config.TablePrefix}persons_staging_{destinationId}";

    public static BigQueryTableDefinition EventsDefinition(BigQueryConfig config) => new(
        EventsTable(config),
        new BigQuerySchema([
            new BigQueryField("project_id", "INT64", "REQUIRED"),
            new BigQueryField("event", "STRING", "NULLABLE"),
            new BigQueryField("event_id", "STRING", "NULLABLE"),
            new BigQueryField("timestamp", "TIMESTAMP", "NULLABLE"),
            new BigQueryField("distinct_id", "STRING", "NULLABLE"),
            new BigQueryField("person", "STRING", "NULLABLE"),
            new BigQueryField("session_id", "STRING", "NULLABLE"),
            new BigQueryField("ip", "STRING", "NULLABLE"),
            new BigQueryField("lib", "STRING", "NULLABLE"),
            new BigQueryField("lib_version", "STRING", "NULLABLE"),
            new BigQueryField("item_id", "STRING", "NULLABLE"),
            new BigQueryField("properties", "STRING", "NULLABLE"),
        ]),
        new BigQueryTimePartitioning("DAY", "timestamp"),
        new BigQueryClustering(["project_id"]));

    public static BigQueryTableDefinition PersonsDefinition(BigQueryConfig config) => new(
        PersonsTable(config),
        new BigQuerySchema([
            new BigQueryField("project_id", "INT64", "REQUIRED"),
            new BigQueryField("person_id", "STRING", "REQUIRED"),
            new BigQueryField("is_identified", "BOOL", "NULLABLE"),
            new BigQueryField("properties", "STRING", "NULLABLE"),
            new BigQueryField("created_at", "TIMESTAMP", "NULLABLE"),
            new BigQueryField("updated_at", "TIMESTAMP", "NULLABLE"),
            new BigQueryField("distinct_ids", "STRING", "REPEATED"),
        ]),
        null,
        new BigQueryClustering(["project_id"]));

    public static string TableRef(string projectId, string dataset, string table)
    {
        if (!IsProject(projectId)) throw new FormatException("Invalid BigQuery project id");
        if (!IsDataset(dataset)) throw new FormatException("Invalid BigQuery dataset");
        if (!IsTable(table)) throw new FormatException("Invalid BigQuery table");
        return $"`{projectId}.{dataset}.{table}`";
    }

    public static bool IsProject(string value) =>
        value.Length is >= 6 and <= 30 && char.IsAsciiLetter(value[0]) && char.IsAsciiLetterOrDigit(value[^1]) &&
        value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    public static bool IsDataset(string value) =>
        value.Length is >= 1 and <= 1024 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    public static bool IsTable(string value) =>
        value.Length is >= 1 and <= 1024 && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');

    public static bool IsTablePrefix(string value) =>
        value.Length is >= 1 and <= 41 && (char.IsAsciiLetterLower(value[0]) || value[0] == '_') &&
        value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');
}
