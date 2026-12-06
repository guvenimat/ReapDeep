using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using ReapDeep.Destinations;

namespace ReapDeep.QueryApi.Sso;

public sealed class SsoHttpException(string message) : Exception(message);

public sealed record SsoHttpResponse(int Status, byte[] Body);

public sealed class SsoHttp : IDisposable
{
    public const int MaxResponseBytes = 1_048_576;
    public const string UserAgent = "ReapDeep-SSO/1.0";

    readonly HttpClient _client;

    public SsoHttp(SsoOptions options)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = WebhookGuard.GuardedConnectCallback(options.AllowPrivateIdentityProviders),
        };
        _client = new HttpClient(handler) { Timeout = options.HttpTimeout, MaxResponseContentBufferSize = MaxResponseBytes };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public Task<SsoHttpResponse> GetAsync(string url, CancellationToken ct) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Get, url), ct);

    public Task<SsoHttpResponse> PostFormAsync(string url, string form, string? authorization, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(form, Encoding.UTF8, "application/x-www-form-urlencoded"),
        };
        if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        return SendAsync(request, ct);
    }

    async Task<SsoHttpResponse> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            try
            {
                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (response.Content.Headers.ContentLength is > MaxResponseBytes) throw new SsoHttpException("The identity provider response is too large");
                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                using var buffer = new MemoryStream();
                var chunk = new byte[16 * 1024];
                int read;
                while ((read = await stream.ReadAsync(chunk, ct)) > 0)
                {
                    if (buffer.Length + read > MaxResponseBytes) throw new SsoHttpException("The identity provider response is too large");
                    buffer.Write(chunk, 0, read);
                }
                return new SsoHttpResponse((int)response.StatusCode, buffer.ToArray());
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
            {
                if (ct.IsCancellationRequested) throw;
                throw new SsoHttpException("The identity provider could not be reached");
            }
        }
    }

    public void Dispose() => _client.Dispose();
}
