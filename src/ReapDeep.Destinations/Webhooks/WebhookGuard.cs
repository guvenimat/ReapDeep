using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace ReapDeep.Destinations;

public enum WebhookGuardStatus
{
    Allowed,
    Invalid,
    Unresolved,
    Private,
}

public sealed record WebhookGuardResult(WebhookGuardStatus Status, IPAddress? Address = null, string? Error = null);

public static class WebhookGuard
{
    public const int MaxUrlLength = 2000;

    public static Uri ParseUrl(string? url, bool requireHttps, string fieldName = "webhook_url")
    {
        var text = url?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > MaxUrlLength)
            throw new FormatException($"{fieldName} must be an http or https URL without credentials");
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo))
            throw new FormatException($"{fieldName} must be an http or https URL without credentials");
        if (requireHttps && uri.Scheme != "https")
            throw new FormatException($"{fieldName} must use https");
        return uri;
    }

    public static async Task<WebhookGuardResult> ResolveAllowedAsync(string host, bool allowPrivate, CancellationToken ct)
    {
        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            return new WebhookGuardResult(WebhookGuardStatus.Unresolved, Error: $"host '{host}' does not resolve");
        }
        if (addresses.Length == 0) return new WebhookGuardResult(WebhookGuardStatus.Unresolved, Error: $"host '{host}' does not resolve");
        if (!allowPrivate && addresses.FirstOrDefault(IsPrivate) is { } blocked)
            return new WebhookGuardResult(WebhookGuardStatus.Private, blocked, $"{host} resolves to a private or local address ({blocked})");
        return new WebhookGuardResult(WebhookGuardStatus.Allowed, addresses[0]);
    }

    public static Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> GuardedConnectCallback(bool allowPrivate) =>
        async (ctx, ct) =>
        {
            var guard = await ResolveAllowedAsync(ctx.DnsEndPoint.Host, allowPrivate, ct);
            if (guard.Status != WebhookGuardStatus.Allowed || guard.Address is null)
                throw new DestinationWebhookBlockedException(guard.Error ?? "The target is blocked");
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
        };

    public static bool IsPrivate(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast)
            return true;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var v6 = ip.GetAddressBytes();
            if (EmbeddedIpv4(v6) is { } inner) return IsPrivate(inner);
            return (v6[0] & 0xFE) == 0xFC;
        }
        var b = ip.GetAddressBytes();
        return b[0] switch
        {
            0 or 10 or 127 => true,
            100 => b[1] is >= 64 and <= 127,
            169 => b[1] == 254,
            172 => b[1] is >= 16 and <= 31,
            192 => b[1] == 168 || (b[1] == 0 && b[2] == 0),
            >= 224 => true,
            _ => false,
        };
    }

    static IPAddress? EmbeddedIpv4(byte[] v6)
    {
        if (v6[0] == 0x00 && v6[1] == 0x64 && v6[2] == 0xFF && v6[3] == 0x9B && v6.AsSpan(4, 8).IndexOfAnyExcept((byte)0) < 0)
            return new IPAddress(v6.AsSpan(12, 4));
        if (v6[0] == 0x20 && v6[1] == 0x02) return new IPAddress(v6.AsSpan(2, 4));
        if (v6.AsSpan(0, 12).IndexOfAnyExcept((byte)0) < 0 && v6.AsSpan(12).IndexOfAnyExcept((byte)0) >= 0) return new IPAddress(v6.AsSpan(12, 4));
        return null;
    }
}
