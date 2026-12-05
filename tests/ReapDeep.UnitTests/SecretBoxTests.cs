using System.Security.Cryptography;
using System.Text;
using ReapDeep.Destinations;

namespace ReapDeep.UnitTests;

public class SecretBoxTests
{
    static readonly byte[] Key = SHA256.HashData("unit-test-key"u8.ToArray());

    [Fact]
    public void Round_trip_preserves_the_plaintext()
    {
        var box = new SecretBox(Key);
        var encrypted = box.Encrypt("hello");
        Assert.Equal("hello", box.Decrypt(encrypted));
    }

    [Fact]
    public void Ciphertext_starts_with_the_version_and_key_id()
    {
        var box = new SecretBox(Key);
        var parts = box.Encrypt("hello").Split(':');
        Assert.Equal(SecretBox.Version, parts[0]);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Key))[..8], parts[1]);
    }

    [Fact]
    public void Tampered_ciphertext_fails()
    {
        var box = new SecretBox(Key);
        var encrypted = box.Encrypt("hello");
        var parts = encrypted.Split(':');
        var payload = Convert.FromBase64String(parts[2]);
        payload[^1] ^= 0xff;
        Assert.Throws<CryptographicException>(() => box.Decrypt($"{parts[0]}:{parts[1]}:{Convert.ToBase64String(payload)}"));
    }

    [Fact]
    public void Wrong_key_fails()
    {
        var encrypted = new SecretBox(Key).Encrypt("hello");
        var other = new SecretBox(SHA256.HashData("other-key"u8.ToArray()));
        Assert.Throws<CryptographicException>(() => other.Decrypt(encrypted));
    }

    [Fact]
    public void Key_must_be_32_bytes()
    {
        Assert.Throws<ArgumentException>(() => new SecretBox(new byte[31]));
        Assert.Throws<ArgumentException>(() => new SecretBox(Convert.ToBase64String(Encoding.UTF8.GetBytes("short"))));
    }
}
