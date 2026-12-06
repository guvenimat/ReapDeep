using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ReapDeep.QueryApi.Sso;

public sealed class SsoDiscoveryException(string message) : Exception(message);

public sealed class SsoTokenException(string message) : Exception(message);

public sealed record OidcDiscovery(string Issuer, string AuthorizationEndpoint, string TokenEndpoint, string JwksUri,
    List<string>? TokenEndpointAuthMethodsSupported);

public sealed class OidcClient(SsoHttp http, SsoOptions options)
{
    public const int MaxJwksKeys = 100;

    sealed record DiscoveryEntry(OidcDiscovery Document, DateTimeOffset Expires);
    sealed record JwksEntry(Dictionary<string, OidcSigningKey> Keys, DateTimeOffset Expires);

    readonly ConcurrentDictionary<string, DiscoveryEntry> _discovery = new(StringComparer.Ordinal);
    readonly ConcurrentDictionary<string, JwksEntry> _jwks = new(StringComparer.Ordinal);
    readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<OidcDiscovery> GetDiscoveryAsync(string issuer, bool refresh, CancellationToken ct)
    {
        if (!refresh && TryGet(_discovery, issuer, out var cached)) return cached.Document;
        await _gate.WaitAsync(ct);
        try
        {
            if (!refresh && TryGet(_discovery, issuer, out cached)) return cached.Document;
            var url = SsoRules.Rewrite(issuer.TrimEnd('/') + "/.well-known/openid-configuration", options.BackchannelRewrites);
            var response = await http.GetAsync(url, ct);
            if (response.Status != 200) throw new SsoDiscoveryException("The discovery document is not reachable");
            var document = ParseDiscovery(response.Body, issuer);
            _discovery[issuer] = new DiscoveryEntry(document, DateTimeOffset.UtcNow + options.JwksCacheTtl);
            return document;
        }
        catch (SsoHttpException ex)
        {
            throw new SsoDiscoveryException(ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> ExchangeCodeAsync(OidcDiscovery discovery, string clientId, string clientSecret, string code, string redirectUri,
        string verifier, CancellationToken ct)
    {
        var form = new StringBuilder()
            .Append("grant_type=authorization_code")
            .Append("&code=").Append(Uri.EscapeDataString(code))
            .Append("&redirect_uri=").Append(Uri.EscapeDataString(redirectUri))
            .Append("&code_verifier=").Append(Uri.EscapeDataString(verifier));
        string? authorization = null;
        if (discovery.TokenEndpointAuthMethodsSupported is null ||
            discovery.TokenEndpointAuthMethodsSupported.Contains("client_secret_basic", StringComparer.Ordinal))
        {
            authorization = "Basic " + SsoRules.BasicAuthorization(clientId, clientSecret);
        }
        else
        {
            form.Append("&client_id=").Append(Uri.EscapeDataString(clientId));
            form.Append("&client_secret=").Append(Uri.EscapeDataString(clientSecret));
        }

        var url = SsoRules.Rewrite(discovery.TokenEndpoint, options.BackchannelRewrites);
        SsoHttpResponse response;
        try
        {
            response = await http.PostFormAsync(url, form.ToString(), authorization, ct);
        }
        catch (SsoHttpException ex)
        {
            throw new SsoTokenException(ex.Message);
        }
        if (response.Status is < 200 or >= 300) throw new SsoTokenException($"The token endpoint returned HTTP {response.Status}");
        return ParseIdToken(response.Body);
    }

    public async Task<IdTokenResult> ValidateIdTokenAsync(OidcDiscovery discovery, string issuer, string clientId, string nonce, string idToken,
        CancellationToken ct)
    {
        var keys = await GetJwksAsync(discovery.JwksUri, issuer, force: false, ct);
        var result = IdTokenValidator.Validate(idToken, keys, issuer, clientId, nonce, DateTimeOffset.UtcNow, options.ClockSkew);
        if (result.Failure != IdTokenFailure.KeyNotFound) return result;
        keys = await GetJwksAsync(discovery.JwksUri, issuer, force: true, ct);
        return IdTokenValidator.Validate(idToken, keys, issuer, clientId, nonce, DateTimeOffset.UtcNow, options.ClockSkew);
    }

    async Task<Dictionary<string, OidcSigningKey>> GetJwksAsync(string jwksUri, string issuer, bool force, CancellationToken ct)
    {
        if (!force && TryGet(_jwks, issuer, out var cached)) return cached.Keys;
        await _gate.WaitAsync(ct);
        try
        {
            if (!force && TryGet(_jwks, issuer, out cached)) return cached.Keys;
            var url = SsoRules.Rewrite(jwksUri, options.BackchannelRewrites);
            var response = await http.GetAsync(url, ct);
            if (response.Status != 200) throw new SsoDiscoveryException("The signing keys are not reachable");
            var keys = ParseJwks(response.Body);
            _jwks[issuer] = new JwksEntry(keys, DateTimeOffset.UtcNow + options.JwksCacheTtl);
            return keys;
        }
        catch (SsoHttpException ex)
        {
            throw new SsoDiscoveryException(ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    static bool TryGet<T>(ConcurrentDictionary<string, T> cache, string key, out T value) where T : class
    {
        if (cache.TryGetValue(key, out var entry) && EntryExpiry(entry) > DateTimeOffset.UtcNow)
        {
            value = entry;
            return true;
        }
        value = default!;
        return false;
    }

    static DateTimeOffset EntryExpiry<T>(T entry) => entry switch
    {
        DiscoveryEntry discovery => discovery.Expires,
        JwksEntry jwks => jwks.Expires,
        _ => DateTimeOffset.MinValue,
    };

    static OidcDiscovery ParseDiscovery(byte[] body, string issuer)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new SsoDiscoveryException("The discovery document is invalid");
            var documentIssuer = String(root, "issuer");
            if (!string.Equals(documentIssuer, issuer, StringComparison.Ordinal))
                throw new SsoDiscoveryException("The discovery document issuer does not match the configured issuer");
            var authorization = Endpoint(root, "authorization_endpoint");
            var token = Endpoint(root, "token_endpoint");
            var jwks = Endpoint(root, "jwks_uri");
            List<string>? methods = null;
            if (root.TryGetProperty("token_endpoint_auth_methods_supported", out var supported) && supported.ValueKind == JsonValueKind.Array)
            {
                methods = [];
                foreach (var entry in supported.EnumerateArray())
                    if (entry.ValueKind == JsonValueKind.String) methods.Add(entry.GetString()!);
            }
            return new OidcDiscovery(issuer, authorization, token, jwks, methods);
        }
        catch (JsonException)
        {
            throw new SsoDiscoveryException("The discovery document is not valid JSON");
        }
    }

    static string String(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : throw new SsoDiscoveryException($"The discovery document has no {name}");

    static string Endpoint(JsonElement root, string name)
    {
        var url = String(root, name);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host))
            throw new SsoDiscoveryException($"The discovery document has an invalid {name}");
        return url;
    }

    static string ParseIdToken(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("id_token", out var value) && value.ValueKind == JsonValueKind.String &&
                   value.GetString() is { Length: > 0 } token
                ? token
                : throw new SsoTokenException("The token response has no id_token");
        }
        catch (JsonException)
        {
            throw new SsoTokenException("The token response is not valid JSON");
        }
    }

    static Dictionary<string, OidcSigningKey> ParseJwks(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("keys", out var keys) || keys.ValueKind != JsonValueKind.Array)
                throw new SsoDiscoveryException("The signing keys document is invalid");
            var result = new Dictionary<string, OidcSigningKey>(StringComparer.Ordinal);
            var count = 0;
            foreach (var key in keys.EnumerateArray())
            {
                if (count++ >= MaxJwksKeys) break;
                if (key.ValueKind != JsonValueKind.Object) continue;
                if (Optional(key, "kid") is not { Length: > 0 } kid || Optional(key, "kty") is not { } kty) continue;
                var alg = Optional(key, "alg");
                var use = Optional(key, "use");
                if (kty == "RSA")
                {
                    if (Optional(key, "n") is not { } modulus || Optional(key, "e") is not { } exponent) continue;
                    try
                    {
                        result[kid] = new OidcSigningKey
                        {
                            Kid = kid, Kty = kty, Alg = alg, Use = use,
                            Rsa = new RSAParameters { Modulus = IdTokenValidator.Base64UrlDecode(modulus), Exponent = IdTokenValidator.Base64UrlDecode(exponent) },
                        };
                    }
                    catch (FormatException)
                    {
                    }
                }
                else if (kty == "EC")
                {
                    if (Optional(key, "crv") != "P-256" || Optional(key, "x") is not { } x || Optional(key, "y") is not { } y) continue;
                    try
                    {
                        result[kid] = new OidcSigningKey
                        {
                            Kid = kid, Kty = kty, Alg = alg, Use = use,
                            Ec = new ECParameters
                            {
                                Curve = ECCurve.NamedCurves.nistP256,
                                Q = new ECPoint { X = IdTokenValidator.Base64UrlDecode(x), Y = IdTokenValidator.Base64UrlDecode(y) },
                            },
                        };
                    }
                    catch (FormatException)
                    {
                    }
                }
            }
            return result;
        }
        catch (JsonException)
        {
            throw new SsoDiscoveryException("The signing keys document is not valid JSON");
        }
    }

    static string? Optional(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
