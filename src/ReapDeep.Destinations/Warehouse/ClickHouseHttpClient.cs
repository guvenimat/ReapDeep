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
        await ExecuteAsync(ClickHouseSql.SelectOne(), null, null, ct);
        var exists = await ExecuteAsync(ClickHouseSql.ExistsDatabase(database), null, null, ct);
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
