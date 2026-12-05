using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ReapDeep.Destinations;

public sealed class GoogleServiceAccountToken : IDisposable
{
    public const string DefaultTokenUri = "https://oauth2.googleapis.com/token";
    static readonly string[] AllowedTokenUris = [DefaultTokenUri, "https://accounts.google.com/o/oauth2/token"];

    readonly ServiceAccountKey _key;
    readonly HttpClient _client;
    string? _token;
    DateTimeOffset _expiresAt;

    public GoogleServiceAccountToken(ServiceAccountKey key, TimeSpan timeout, HttpClient? client = null)
    {
        if (key.Type != "service_account" || string.IsNullOrWhiteSpace(key.ClientEmail) || string.IsNullOrWhiteSpace(key.PrivateKey))
            throw new FormatException("service_account_json must be a service account with client_email and private_key");
        _key = key;
        _client = client ?? new HttpClient { Timeout = timeout };
        TokenUri = ValidateTokenUri(key.TokenUri);
    }

    public string TokenUri { get; }

    public static ServiceAccountKey Parse(string json) =>
        JsonSerializer.Deserialize(json, DestinationJsonContext.Default.ServiceAccountKey) ??
        throw new FormatException("service_account_json is not valid JSON");

    public async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        if (_token is not null && DateTimeOffset.UtcNow < _expiresAt.AddMinutes(-5)) return _token;
        var assertion = CreateAssertion(DateTimeOffset.UtcNow);
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUri)
        {
            Content = new StringContent(
                "grant_type=" + Uri.EscapeDataString("urn:ietf:params:oauth:grant-type:jwt-bearer") +
                "&assertion=" + Uri.EscapeDataString(assertion),
                Encoding.UTF8,
                "application/x-www-form-urlencoded"),
        };
        using var response = await _client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new BigQueryException($"Token endpoint returned HTTP {(int)response.StatusCode}", transient: (int)response.StatusCode is 429 or >= 500);
        var token = JsonSerializer.Deserialize(text, BigQueryJsonContext.Default.BigQueryTokenResponse) ??
                    throw new BigQueryException("Token response is empty", transient: false);
        _token = token.AccessToken;
        _expiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, token.ExpiresIn));
        return _token;
    }

    public string CreateAssertion(DateTimeOffset now)
    {
        var header = Base64Url(BuildJson(w =>
        {
            w.WriteString("alg", "RS256");
            w.WriteString("typ", "JWT");
        }));
        var payload = Base64Url(BuildJson(w =>
        {
            w.WriteString("iss", _key.ClientEmail);
            w.WriteString("scope", "https://www.googleapis.com/auth/bigquery");
            w.WriteString("aud", TokenUri);
            w.WriteNumber("iat", now.ToUnixTimeSeconds());
            w.WriteNumber("exp", now.AddHours(1).ToUnixTimeSeconds());
        }));
        var input = Encoding.ASCII.GetBytes(header + "." + payload);
        using var rsa = RSA.Create();
        rsa.ImportFromPem(_key.PrivateKey);
        var signature = rsa.SignData(input, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return header + "." + payload + "." + Base64Url(signature);
    }

    static byte[] BuildJson(Action<Utf8JsonWriter> write)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        write(writer);
        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    static string ValidateTokenUri(string? uri)
    {
        var value = string.IsNullOrWhiteSpace(uri) ? DefaultTokenUri : uri;
        if (!AllowedTokenUris.Contains(value, StringComparer.Ordinal))
            throw new FormatException("service_account_json token_uri is not allowed");
        return value;
    }

    static string Base64Url(ReadOnlySpan<byte> value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public void Dispose() => _client.Dispose();
}

public sealed class BigQueryException(string message, bool transient, string? reason = null) : Exception(message)
{
    public bool Transient { get; } = transient;
    public string? Reason { get; } = reason;
}
