using System.Net;
using System.Net.Http;
using System.Text;

namespace ReapDeep.Destinations;

public sealed record ClickHouseResult(bool Success, int StatusCode, string Body, string? ExceptionCode);

public sealed class ClickHouseException(int? code, string message, bool transient) : Exception(message)
{
    public int? Code { get; } = code;
    public bool Transient { get; } = transient;
}

public interface IClickHouseClient
{
    Task<ClickHouseResult> ExecuteAsync(string query, Stream? body, string? contentEncoding, CancellationToken ct);
    Task DropPartitionAsync(string query, CancellationToken ct);
    Task TestAsync(string database, CancellationToken ct);
}

public sealed class ClickHouseHttpClient : IClickHouseClient, IDisposable
{
    readonly HttpClient _client;
    readonly ClickHouseConfig _config;
    readonly DestinationSecrets _secrets;

    public ClickHouseHttpClient(ClickHouseConfig config, DestinationSecrets secrets, bool allowPrivateTargets, TimeSpan timeout, HttpMessageHandler? handler = null)
    {
        _config = config;
        _secrets = secrets;
        handler ??= new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = WebhookGuard.GuardedConnectCallback(allowPrivateTargets),
        };
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
    }

    public async Task<ClickHouseResult> ExecuteAsync(string query, Stream? body, string? contentEncoding, CancellationToken ct)
    {
        var url = BuildUrl(query);
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (!string.IsNullOrWhiteSpace(_secrets.ClickHouseUsername))
            request.Headers.TryAddWithoutValidation("X-ClickHouse-User", _secrets.ClickHouseUsername);
        if (!string.IsNullOrWhiteSpace(_secrets.ClickHousePassword))
            request.Headers.TryAddWithoutValidation("X-ClickHouse-Key", _secrets.ClickHousePassword);
        if (body is not null)
        {
            var content = new StreamContent(body);
            content.Headers.TryAddWithoutValidation("Content-Type", "application/octet-stream");
            if (contentEncoding is not null)
                content.Headers.TryAddWithoutValidation("Content-Encoding", contentEncoding);
            request.Content = content;
        }

        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        var exceptionCode = response.Headers.TryGetValues("X-ClickHouse-Exception-Code", out var values)
            ? values.FirstOrDefault()
            : null;
        var hasException = exceptionCode is not null || text.Contains("Code: ", StringComparison.Ordinal) && text.Contains("Exception", StringComparison.Ordinal);
        var success = (int)response.StatusCode is >= 200 and < 300 && !hasException;
        var result = new ClickHouseResult(success, (int)response.StatusCode, text, exceptionCode);
        if (!success) throw Classify(result);
        return result;
    }

    public async Task DropPartitionAsync(string query, CancellationToken ct)
    {
        try
        {
            await ExecuteAsync(query, null, null, ct);
        }
        catch (ClickHouseException ex) when (ex.Code == 257)
        {
        }
    }

    public async Task TestAsync(string database, CancellationToken ct)
    {
        await ExecuteAsync("SELECT 1", null, null, ct);
        var exists = await ExecuteAsync($"EXISTS DATABASE {ClickHouseSql.QuoteIdentifier(database)}", null, null, ct);
        if (exists.Body.Trim() != "1")
            throw new ClickHouseException(81, $"Database '{database}' does not exist", false);
    }

    Uri BuildUrl(string query)
    {
        var builder = new UriBuilder(_config.Url.TrimEnd('/'));
        var parameters = new List<string>
        {
            "query=" + Uri.EscapeDataString(query),
            "database=" + Uri.EscapeDataString(_config.Database),
            "wait_end_of_query=1",
            "date_time_input_format=best_effort",
            "input_format_skip_unknown_fields=1",
        };
        builder.Query = string.Join("&", parameters);
        return builder.Uri;
    }

    static ClickHouseException Classify(ClickHouseResult result)
    {
        int? code = int.TryParse(result.ExceptionCode, out var parsed) ? parsed : null;
        var transient = result.StatusCode is 429 or >= 500 || code is null && result.StatusCode == 0;
        if (code is 516 or 81 or 60 or 257) transient = false;
        if (result.StatusCode is >= 400 and < 500 && result.StatusCode != 429) transient = false;
        var message = result.Body.Length > 2000 ? result.Body[..2000] : result.Body;
        if (string.IsNullOrWhiteSpace(message)) message = $"ClickHouse request failed with HTTP {result.StatusCode}";
        return new ClickHouseException(code, message, transient);
    }

    public void Dispose() => _client.Dispose();
}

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

    static string EventsPartition(long projectId, DateOnly day) =>
        $"tuple({projectId.ToString(System.Globalization.CultureInfo.InvariantCulture)}, {day:yyyyMMdd})";
}
