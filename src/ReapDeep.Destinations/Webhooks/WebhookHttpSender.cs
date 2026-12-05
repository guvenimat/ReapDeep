using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace ReapDeep.Destinations;

public sealed record WebhookSendResult(int? Status, string? Error, bool Retryable, TimeSpan? RetryAfter);

public sealed class WebhookHttpSender : IDisposable
{
    readonly HttpClient _http;
    readonly bool _allowPrivate;

    public WebhookHttpSender(bool allowPrivate, string userAgent = "ReapDeep-Destinations/1.0")
    {
        _allowPrivate = allowPrivate;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = async (ctx, ct) =>
            {
                var guard = await WebhookGuard.ResolveAllowedAsync(ctx.DnsEndPoint.Host, _allowPrivate, ct);
                if (guard.Status != WebhookGuardStatus.Allowed || guard.Address is null)
                    throw new DestinationWebhookBlockedException(guard.Error ?? "The webhook target is blocked");
                var socket = new Socket(guard.Address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(guard.Address, ctx.DnsEndPoint.Port), ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        _http = new HttpClient(handler);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
    }

    public async Task<WebhookSendResult> SendAsync(Uri uri, ReadOnlyMemory<byte> body, IReadOnlyDictionary<string, string> headers,
        TimeSpan timeout, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new ByteArrayContent(body.ToArray()) };
        req.Headers.ConnectionClose = true;
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        foreach (var (name, value) in headers) req.Headers.TryAddWithoutValidation(name, value);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            using var res = await _http.SendAsync(req, cts.Token);
            var status = (int)res.StatusCode;
            var retryAfter = RetryAfter(res);
            return res.IsSuccessStatusCode
                ? new WebhookSendResult(status, null, false, null)
                : new WebhookSendResult(status, $"HTTP {status}", Retryable(status), retryAfter);
        }
        catch (DestinationWebhookBlockedException ex)
        {
            return new WebhookSendResult(null, ex.Message, false, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            for (var inner = ex; inner is not null; inner = inner.InnerException)
                if (inner is DestinationWebhookBlockedException blocked)
                    return new WebhookSendResult(null, blocked.Message, false, null);
            return new WebhookSendResult(null, ex.Message, true, null);
        }
    }

    public static bool Retryable(int? status) => status is null or 408 or 429 or >= 500;

    static TimeSpan? RetryAfter(HttpResponseMessage res)
    {
        if (res.Headers.RetryAfter is not { } header) return null;
        if (header.Delta is { } delta) return delta;
        if (header.Date is { } date)
        {
            var delay = date - DateTimeOffset.UtcNow;
            return delay > TimeSpan.Zero ? delay : null;
        }
        return null;
    }

    public void Dispose() => _http.Dispose();
}

public sealed class DestinationWebhookBlockedException(string message) : Exception(message);
