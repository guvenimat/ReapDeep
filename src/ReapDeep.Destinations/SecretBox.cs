using System.Security.Cryptography;
using System.Text;

namespace ReapDeep.Destinations;

public sealed class SecretBox
{
    public const string Version = "v1";
    const int NonceBytes = 12;
    const int TagBytes = 16;

    readonly byte[] _key;
    readonly string _keyId;

    public SecretBox(byte[] key)
    {
        if (key.Length != 32) throw new ArgumentException("The destinations encryption key must be 32 bytes", nameof(key));
        _key = key;
        _keyId = Convert.ToHexStringLower(SHA256.HashData(key))[..8];
    }

    public SecretBox(string base64Key) : this(ParseKey(base64Key))
    {
    }

    public static byte[] ParseKey(string base64Key)
    {
        if (string.IsNullOrWhiteSpace(base64Key)) throw new FormatException("The destinations encryption key is not set");
        try
        {
            return Convert.FromBase64String(base64Key.Trim());
        }
        catch (FormatException)
        {
            throw new FormatException("The destinations encryption key must be base64");
        }
    }

    public string Encrypt(string plaintext)
    {
        var bytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var ciphertext = new byte[bytes.Length];
        var tag = new byte[TagBytes];
        using var aes = new AesGcm(_key, TagBytes);
        aes.Encrypt(nonce, bytes, ciphertext, tag);
        var payload = new byte[nonce.Length + ciphertext.Length + tag.Length];
        nonce.CopyTo(payload, 0);
        ciphertext.CopyTo(payload, nonce.Length);
        tag.CopyTo(payload, nonce.Length + ciphertext.Length);
        return $"{Version}:{_keyId}:{Convert.ToBase64String(payload)}";
    }

    public string Decrypt(string ciphertext)
    {
        var parts = ciphertext.Split(':');
        if (parts.Length != 3 || parts[0] != Version)
            throw new CryptographicException("The destination secret has an unsupported format");
        if (!string.Equals(parts[1], _keyId, StringComparison.Ordinal))
            throw new CryptographicException("The destination secret was encrypted with a different key");

        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(parts[2]);
        }
        catch (FormatException)
        {
            throw new CryptographicException("The destination secret is not valid base64");
        }
        if (payload.Length < NonceBytes + TagBytes)
            throw new CryptographicException("The destination secret is truncated");

        var nonce = payload.AsSpan(0, NonceBytes);
        var tag = payload.AsSpan(payload.Length - TagBytes, TagBytes);
        var input = payload.AsSpan(NonceBytes, payload.Length - NonceBytes - TagBytes);
        var plaintext = new byte[input.Length];
        try
        {
            using var aes = new AesGcm(_key, TagBytes);
            aes.Decrypt(nonce, input, tag, plaintext);
        }
        catch (CryptographicException)
        {
            throw new CryptographicException("The destination secret could not be decrypted");
        }
        return Encoding.UTF8.GetString(plaintext);
    }
}
