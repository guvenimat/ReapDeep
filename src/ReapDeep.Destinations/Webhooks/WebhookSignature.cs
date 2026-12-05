using System.Security.Cryptography;
using System.Text;

namespace ReapDeep.Destinations;

public static class WebhookSignature
{
    public static string Sign(string secret, byte[] body) => "sha256=" + Hex(secret, body);

    public static string Hex(string secret, byte[] body) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
}
