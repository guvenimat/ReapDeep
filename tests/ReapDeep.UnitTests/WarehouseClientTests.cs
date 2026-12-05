using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ReapDeep.Destinations;

namespace ReapDeep.UnitTests;

public class ClickHouseClientTests
{
    sealed class CaptureHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    [Fact]
    public async Task Request_carries_query_database_auth_and_wait_end_of_query()
    {
        var handler = new CaptureHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("1\n") });
        using var client = new ClickHouseHttpClient(new ClickHouseConfig("http://clickhouse:8123", "analytics_sink", "reapdeep_", 0),
            new DestinationSecrets(null, null, null, null, null, null, "user", "pass"), true, TimeSpan.FromSeconds(5), handler);
        await client.TestAsync("analytics_sink", CancellationToken.None);
        var first = handler.Requests[0];
        Assert.Contains("query=SELECT%201", first.RequestUri!.Query);
        Assert.Contains("database=analytics_sink", first.RequestUri.Query);
        Assert.Contains("wait_end_of_query=1", first.RequestUri.Query);
        Assert.Equal("user", first.Headers.GetValues("X-ClickHouse-User").Single());
        Assert.Equal("pass", first.Headers.GetValues("X-ClickHouse-Key").Single());
    }

    [Fact]
    public async Task Exception_header_marks_the_response_as_failed()
    {
        var handler = new CaptureHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("DB::Exception: no") };
            response.Headers.Add("X-ClickHouse-Exception-Code", "81");
            return response;
        });
        using var client = new ClickHouseHttpClient(new ClickHouseConfig("http://clickhouse:8123", "db", "reapdeep_", 0),
            new DestinationSecrets(null, null, null, null, null, null), true, TimeSpan.FromSeconds(5), handler);
        var error = await Assert.ThrowsAsync<ClickHouseException>(() => client.ExecuteAsync("SELECT 1", null, null, CancellationToken.None));
        Assert.Equal(81, error.Code);
        Assert.False(error.Transient);
    }

    [Fact]
    public void Partition_sql_uses_validated_identifiers_and_invariant_numbers()
    {
        var config = new ClickHouseConfig("http://clickhouse:8123", "db", "reapdeep_", 0);
        var sql = ClickHouseSql.ReplaceEventsPartition(config, "reapdeep_events_staging_7", 7, new DateOnly(2026, 12, 6));
        Assert.Contains("REPLACE PARTITION tuple(7, 20261206)", sql);
        Assert.Contains("`db`.`reapdeep_events`", sql);
        Assert.Throws<FormatException>(() => ClickHouseSql.QuoteIdentifier("bad`name"));
    }
}

public class BigQueryClientTests
{
    sealed class CaptureHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request, body));
            return respond(request);
        }
    }

    [Fact]
    public void Jwt_has_expected_claims_and_verifies()
    {
        using var rsa = RSA.Create(2048);
        var key = new ServiceAccountKey("service_account", "p", "k", rsa.ExportPkcs8PrivateKeyPem(), "svc@example.com", null);
        using var token = new GoogleServiceAccountToken(key, TimeSpan.FromSeconds(5));
        var assertion = token.CreateAssertion(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        var parts = assertion.Split('.');
        Assert.Equal(3, parts.Length);
        var header = JsonDocument.Parse(Base64Url(parts[0])).RootElement;
        var payload = JsonDocument.Parse(Base64Url(parts[1])).RootElement;
        Assert.Equal("RS256", header.GetProperty("alg").GetString());
        Assert.Equal("svc@example.com", payload.GetProperty("iss").GetString());
        Assert.Equal(GoogleServiceAccountToken.DefaultTokenUri, payload.GetProperty("aud").GetString());
        using var publicKey = RSA.Create();
        publicKey.ImportParameters(rsa.ExportParameters(false));
        Assert.True(publicKey.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Convert.FromBase64String(Pad(parts[2].Replace('-', '+').Replace('_', '/'))),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    [Fact]
    public void Token_uri_must_be_allow_listed()
    {
        using var rsa = RSA.Create(2048);
        var key = new ServiceAccountKey("service_account", "p", "k", rsa.ExportPkcs8PrivateKeyPem(), "svc@example.com", "https://evil.example/token");
        Assert.Throws<FormatException>(() => new GoogleServiceAccountToken(key, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Load_job_is_multipart_related_with_ndjson()
    {
        var jobJson = """{"jobReference":{"projectId":"reapdeep-local","jobId":"j"},"status":{"state":"DONE"}}""";
        var handler = new CaptureHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(jobJson) });
        var path = Path.Combine(Path.GetTempPath(), $"warehouse-{Guid.CreateVersion7():N}.ndjson");
        await File.WriteAllTextAsync(path, """{"project_id":7}""" + "\n");
        try
        {
            using var client = new BigQueryRestClient(new BigQueryConfig("reapdeep-local", "analytics_sink", null, "reapdeep_", "http://emulator:9050", 0),
                new DestinationSecrets(null, null, null, null, null, null), true, TimeSpan.FromSeconds(5), 1, 10, handler);
            var definition = BigQueryTables.EventsDefinition(new BigQueryConfig("reapdeep-local", "analytics_sink", null, "reapdeep_", "http://emulator:9050", 0));
            await client.InsertLoadJobAsync(definition.TableId, path, definition, CancellationToken.None);
            var request = handler.Requests[0].Request;
            Assert.Contains("/upload/bigquery/v2/projects/reapdeep-local/jobs", request.RequestUri!.AbsoluteUri);
            Assert.Contains("uploadType=multipart", request.RequestUri.Query);
            Assert.StartsWith("multipart/related", request.Content!.Headers.ContentType!.MediaType);
            Assert.Contains("NEWLINE_DELIMITED_JSON", handler.Requests[0].Body);
            Assert.Contains("WRITE_TRUNCATE", handler.Requests[0].Body);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Missing_dataset_is_not_transient()
    {
        var handler = new CaptureHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent("""{"error":{"code":404,"message":"Not found","errors":[{"reason":"notFound","message":"dataset missing"}]}}"""),
        });
        using var client = new BigQueryRestClient(new BigQueryConfig("reapdeep-local", "missing", null, "reapdeep_", "http://emulator:9050", 0),
            new DestinationSecrets(null, null, null, null, null, null), true, TimeSpan.FromSeconds(5), 1, 10, handler);
        var error = await Assert.ThrowsAsync<BigQueryException>(() => client.RequireDatasetAsync(CancellationToken.None));
        Assert.False(error.Transient);
        Assert.Contains("does not exist", error.Message);
    }

    static string Base64Url(string value) => Encoding.UTF8.GetString(Convert.FromBase64String(Pad(value.Replace('-', '+').Replace('_', '/'))));
    static string Pad(string value) => value.PadRight(value.Length + (4 - value.Length % 4) % 4, '=');
}
