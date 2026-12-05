using System.Net;
using System.Net.Sockets;

namespace ReapDeep.Destinations;

public static class DestinationKafkaGuard
{
    public static async Task<string?> CheckBootstrapAsync(string bootstrapServers, bool allowPrivate, CancellationToken ct)
    {
        foreach (var server in bootstrapServers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TrySplit(server, out var host, out _)) return $"Invalid Kafka bootstrap server: {server}";
            IPAddress[] addresses;
            try
            {
                addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct);
            }
            catch (Exception ex) when (ex is SocketException or ArgumentException)
            {
                return $"Kafka bootstrap host '{host}' does not resolve";
            }
            if (addresses.Length == 0) return $"Kafka bootstrap host '{host}' does not resolve";
            if (!allowPrivate && addresses.FirstOrDefault(WebhookGuard.IsPrivate) is { } blocked)
                return $"Kafka bootstrap host '{host}' resolves to a private or local address ({blocked})";
        }
        return null;
    }

    static bool TrySplit(string server, out string host, out int port)
    {
        host = "";
        port = 0;
        if (server.StartsWith('['))
        {
            var end = server.IndexOf(']');
            if (end < 0 || end + 2 > server.Length || server[end + 1] != ':') return false;
            host = server[1..end];
            return int.TryParse(server[(end + 2)..], out port) && port is > 0 and <= 65535;
        }
        var colon = server.LastIndexOf(':');
        if (colon <= 0 || colon == server.Length - 1) return false;
        host = server[..colon];
        return int.TryParse(server[(colon + 1)..], out port) && port is > 0 and <= 65535;
    }
}
