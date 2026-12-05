using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ReapDeep.Destinations;

public interface IBigQueryClient
{
    Task RequireDatasetAsync(CancellationToken ct);
    Task EnsureTableAsync(BigQueryTableDefinition definition, CancellationToken ct);
    Task<BigQueryJob> InsertLoadJobAsync(string stagingTable, string ndjsonPath, BigQueryTableDefinition definition, CancellationToken ct);
    Task<BigQueryJob> InsertQueryJobAsync(string sql, IReadOnlyList<BigQueryQueryParameter> parameters, CancellationToken ct);
    Task<BigQueryJob> GetJobAsync(string jobId, CancellationToken ct);
    Task PollJobAsync(string jobId, CancellationToken ct);
    Task<bool> DatasetExistsAsync(CancellationToken ct);
}

public sealed class BigQueryRestClient : IBigQueryClient, IDisposable
{
    readonly BigQueryConfig _config;
    readonly DestinationSecrets _secrets;
    readonly HttpClient _client;
    readonly GoogleServiceAccountToken? _token;
    readonly string _endpoint;

    public BigQueryRestClient(BigQueryConfig config, DestinationSecrets secrets, bool allowPrivateTargets, TimeSpan timeout, int pollSeconds, int jobTimeoutSeconds, HttpMessageHandler? handler = null)
    {
        _config = config;
        _secrets = secrets;
        _endpoint = (config.Endpoint ?? "https://bigquery.googleapis.com").TrimEnd('/');
        _token = string.IsNullOrWhiteSpace(secrets.ServiceAccountJson)
            ? null
            : new GoogleServiceAccountToken(GoogleServiceAccountToken.Parse(secrets.ServiceAccountJson), timeout);
        handler ??= new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
        };
        if (handler is SocketsHttpHandler sockets && config.Endpoint is not null)
            sockets.ConnectCallback = WebhookGuard.GuardedConnectCallback(allowPrivateTargets);
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
        PollInterval = TimeSpan.FromSeconds(pollSeconds);
        JobTimeout = TimeSpan.FromSeconds(jobTimeoutSeconds);
    }

    TimeSpan PollInterval { get; }
    TimeSpan JobTimeout { get; }

    public async Task RequireDatasetAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, DatasetUrl(), null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new BigQueryException($"dataset '{_config.Dataset}' does not exist", transient: false, "notFound");
        if (!response.IsSuccessStatusCode) throw await ErrorAsync(response, ct);
    }

    public async Task<bool> DatasetExistsAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, DatasetUrl(), null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        if (!response.IsSuccessStatusCode) throw await ErrorAsync(response, ct);
        return true;
    }

    public async Task EnsureTableAsync(BigQueryTableDefinition definition, CancellationToken ct)
    {
        var url = TableUrl(definition.TableId);
        using (var get = await SendAsync(HttpMethod.Get, url, null, ct))
        {
            if (get.IsSuccessStatusCode) return;
            if (get.StatusCode != HttpStatusCode.NotFound) throw await ErrorAsync(get, ct);
        }
        var table = new BigQueryTable(null, new BigQueryTableReference(_config.ProjectId, _config.Dataset, definition.TableId),
            definition.Schema, definition.TimePartitioning, definition.Clustering);
        using var response = await SendAsync(HttpMethod.Post, TablesUrl(), new StringContent(Json(table, BigQueryJsonContext.Default.BigQueryTable), Encoding.UTF8, "application/json"), ct);
        if (!response.IsSuccessStatusCode) throw await ErrorAsync(response, ct);
    }

    public async Task<BigQueryJob> InsertLoadJobAsync(string stagingTable, string ndjsonPath, BigQueryTableDefinition definition, CancellationToken ct)
    {
        var jobId = "reapdeep_" + Guid.NewGuid().ToString("N");
        var job = new BigQueryJob(
            new BigQueryJobReference(_config.ProjectId, jobId, _config.Location),
            new BigQueryJobConfiguration(null, new BigQueryLoadConfiguration(
                new BigQueryTableReference(_config.ProjectId, _config.Dataset, stagingTable),
                "NEWLINE_DELIMITED_JSON",
                "WRITE_TRUNCATE",
                "CREATE_IF_NEEDED",
                definition.Schema)),
            null);
        using var content = new MultipartContent("related", "reapdeep_" + Guid.NewGuid().ToString("N"));
        content.Add(new StringContent(Json(job, BigQueryJsonContext.Default.BigQueryJob), Encoding.UTF8, "application/json"));
        var file = new StreamContent(File.OpenRead(ndjsonPath));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(file);
        using var response = await SendAsync(HttpMethod.Post, UploadJobsUrl(), content, ct);
        if (!response.IsSuccessStatusCode) throw await ErrorAsync(response, ct);
        return await ParseJobAsync(response, ct);
    }

    public async Task<BigQueryJob> InsertQueryJobAsync(string sql, IReadOnlyList<BigQueryQueryParameter> parameters, CancellationToken ct)
    {
        var jobId = "reapdeep_" + Guid.NewGuid().ToString("N");
        var job = new BigQueryJob(
            new BigQueryJobReference(_config.ProjectId, jobId, _config.Location),
            new BigQueryJobConfiguration(new BigQueryQueryConfiguration(sql, false, parameters.ToList()), null),
            null);
        using var response = await SendAsync(HttpMethod.Post, JobsUrl(), new StringContent(Json(job, BigQueryJsonContext.Default.BigQueryJob), Encoding.UTF8, "application/json"), ct);
        if (!response.IsSuccessStatusCode) throw await ErrorAsync(response, ct);
        return await ParseJobAsync(response, ct);
    }

    public async Task<BigQueryJob> GetJobAsync(string jobId, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, JobUrl(jobId), null, ct);
        if (!response.IsSuccessStatusCode) throw await ErrorAsync(response, ct);
        return await ParseJobAsync(response, ct);
    }

    public async Task PollJobAsync(string jobId, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + JobTimeout;
        while (true)
        {
            var job = await GetJobAsync(jobId, ct);
            var status = job.Status;
            if (status is { } jobStatus && string.Equals(jobStatus.State, "DONE", StringComparison.Ordinal))
            {
                if (jobStatus.ErrorResult is { } error)
                    throw new BigQueryException(ErrorText(error), transient: false, error.Reason);
                return;
            }
            if (DateTime.UtcNow >= deadline)
                throw new BigQueryException($"BigQuery job {jobId} did not finish in time", transient: true);
            await Task.Delay(PollInterval, ct);
        }
    }

    async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, HttpContent? content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        var token = _token;
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await token.GetAccessTokenAsync(ct));
        return await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    async Task<BigQueryJob> ParseJobAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize(text, BigQueryJsonContext.Default.BigQueryJob) ??
               throw new BigQueryException("BigQuery job response is empty", transient: false);
    }

    async Task<BigQueryException> ErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        BigQueryErrorResponse? error = null;
        try
        {
            error = JsonSerializer.Deserialize(text, BigQueryJsonContext.Default.BigQueryErrorResponse);
        }
        catch (JsonException)
        {
        }
        var reason = error?.Error?.Errors?.FirstOrDefault()?.Reason;
        var message = error?.Error?.Errors?.FirstOrDefault()?.Message ?? error?.Error?.Message ?? $"BigQuery returned HTTP {(int)response.StatusCode}";
        var transient = (int)response.StatusCode is 429 or >= 500 || reason is "backendError" or "rateLimitExceeded";
        return new BigQueryException(message, transient, reason);
    }

    static string ErrorText(BigQueryError error) => error.Message ?? error.Reason ?? "BigQuery job failed";

    string DatasetUrl() => $"{_endpoint}/bigquery/v2/projects/{Uri.EscapeDataString(_config.ProjectId)}/datasets/{Uri.EscapeDataString(_config.Dataset)}";
    string TablesUrl() => DatasetUrl() + "/tables";
    string TableUrl(string table) => TablesUrl() + "/" + Uri.EscapeDataString(table);
    string JobsUrl() => $"{_endpoint}/bigquery/v2/projects/{Uri.EscapeDataString(_config.ProjectId)}/jobs";
    string JobUrl(string jobId) => JobsUrl() + "/" + Uri.EscapeDataString(jobId);
    string UploadJobsUrl() => $"{_endpoint}/upload/bigquery/v2/projects/{Uri.EscapeDataString(_config.ProjectId)}/jobs?uploadType=multipart";

    static string Json<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo) =>
        JsonSerializer.Serialize(value, typeInfo);

    public void Dispose()
    {
        _token?.Dispose();
        _client.Dispose();
    }
}
