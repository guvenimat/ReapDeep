using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Sso;

namespace ReapDeep.UnitTests;

public class SsoTests
{
    const string Issuer = "https://idp.example.com";
    const string ClientId = "client-1";
    const string Nonce = "nonce-1";
    const string Kid = "key-1";

    static readonly Lazy<(RSA Rsa, OidcSigningKey Key)> Rsa = new(() =>
    {
        var rsa = RSA.Create(2048);
        var parameters = rsa.ExportParameters(false);
        return (rsa, new OidcSigningKey { Kid = Kid, Kty = "RSA", Alg = "RS256", Use = "sig", Rsa = parameters });
    });

    static readonly Lazy<(ECDsa Ec, OidcSigningKey Key)> Ec = new(() =>
    {
        var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = ec.ExportParameters(false);
        return (ec, new OidcSigningKey { Kid = Kid, Kty = "EC", Alg = "ES256", Use = "sig", Ec = parameters });
    });

    [Fact]
    public void The_pkce_challenge_matches_the_rfc_7636_example()
    {
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", SsoRules.Challenge(verifier));
    }

    [Fact]
    public void A_valid_rsa_id_token_passes()
    {
        var now = DateTimeOffset.UtcNow;
        var result = Validate(Token(Header("RS256", Kid), Payload(now)), Rsa.Value.Key);

        Assert.Equal(IdTokenFailure.None, result.Failure);
        Assert.Equal(("user-1", "sso.alice@sso.example.com"), (result.Claims!.Subject, result.Claims.Email));
    }

    [Fact]
    public void A_valid_es256_id_token_passes()
    {
        var now = DateTimeOffset.UtcNow;
        var header = Header("ES256", Kid);
        var payload = Payload(now);
        var signature = Ec.Value.Ec.SignData(Encoding.ASCII.GetBytes(header + "." + payload), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var token = header + "." + payload + "." + Base64Url(signature);

        Assert.Equal(IdTokenFailure.None, Validate(token, Ec.Value.Key).Failure);
    }

    [Fact]
    public void Claim_and_signature_failures_have_distinct_reasons()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(IdTokenFailure.IssuerMismatch, Validate(UnsignedToken(Payload(now, issuer: "https://evil.example.com")), Rsa.Value.Key).Failure);
        Assert.Equal(IdTokenFailure.AudienceMismatch, Validate(UnsignedToken(Payload(now, audience: "other-client")), Rsa.Value.Key).Failure);
        Assert.Equal(IdTokenFailure.AzpMismatch, Validate(UnsignedToken(Payload(now, audience: new[] { ClientId, "other-client" })), Rsa.Value.Key).Failure);
        Assert.Equal(IdTokenFailure.Expired, Validate(UnsignedToken(Payload(now, expires: now.AddMinutes(-10))), Rsa.Value.Key).Failure);
        Assert.Equal(IdTokenFailure.IssuedInFuture, Validate(UnsignedToken(Payload(now, issued: now.AddMinutes(10))), Rsa.Value.Key).Failure);
        Assert.Equal(IdTokenFailure.NonceMismatch, Validate(UnsignedToken(Payload(now, nonce: "other-nonce")), Rsa.Value.Key).Failure);
        Assert.Equal(IdTokenFailure.SubjectInvalid, Validate(UnsignedToken(Payload(now, subject: "")), Rsa.Value.Key).Failure);
        Assert.Equal(IdTokenFailure.EmailMissing, Validate(UnsignedToken(Payload(now, includeEmail: false)), Rsa.Value.Key).Failure);
        Assert.Equal(IdTokenFailure.EmailNotVerified, Validate(UnsignedToken(Payload(now, verified: false)), Rsa.Value.Key).Failure);
        Assert.Equal(IdTokenFailure.EmailNotVerified, Validate(UnsignedToken(Payload(now, includeVerified: false)), Rsa.Value.Key).Failure);
    }

    [Fact]
    public void Email_verified_accepts_the_string_true_only()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(IdTokenFailure.None, Validate(UnsignedToken(Payload(now, verified: "true")), Rsa.Value.Key).Failure);
        Assert.Equal(IdTokenFailure.EmailNotVerified, Validate(UnsignedToken(Payload(now, verified: "false")), Rsa.Value.Key).Failure);
    }

    [Fact]
    public void A_multi_audience_token_with_the_right_azp_passes()    {
        var now = DateTimeOffset.UtcNow;
        var payload = Payload(now, audience: new[] { ClientId, "other-client" }, authorizedParty: ClientId);
        Assert.Equal(IdTokenFailure.None, Validate(UnsignedToken(payload), Rsa.Value.Key).Failure);
    }

    [Fact]
    public void Only_rs256_and_es256_are_accepted()
    {
        var now = DateTimeOffset.UtcNow;
        var payload = Payload(now);
        var none = Header("none", Kid) + "." + payload + ".";
        Assert.Equal(IdTokenFailure.AlgorithmNotAllowed, Validate(none, Rsa.Value.Key).Failure);

        var hsHeader = Header("HS256", Kid);
        var hsSignature = HMACSHA256.HashData(Encoding.ASCII.GetBytes("secret"), Encoding.ASCII.GetBytes(hsHeader + "." + payload));
        Assert.Equal(IdTokenFailure.AlgorithmNotAllowed, Validate(hsHeader + "." + payload + "." + Base64Url(hsSignature), Rsa.Value.Key).Failure);
    }

    [Fact]
    public void An_unknown_kid_and_a_tampered_payload_are_rejected()
    {
        var now = DateTimeOffset.UtcNow;
        var unknown = Token(Header("RS256", "other-key"), Payload(now));
        Assert.Equal(IdTokenFailure.KeyNotFound, Validate(unknown, Rsa.Value.Key).Failure);

        var valid = Token(Header("RS256", Kid), Payload(now));
        var parts = valid.Split('.');
        var payload = Encoding.UTF8.GetString(IdTokenValidator.Base64UrlDecode(parts[1])).Replace("user-1", "user-2");
        var tampered = parts[0] + "." + Base64Url(Encoding.UTF8.GetBytes(payload)) + "." + parts[2];
        Assert.Equal(IdTokenFailure.SignatureInvalid, Validate(tampered, Rsa.Value.Key).Failure);
    }

    [Fact]
    public void Return_to_only_accepts_the_dashboard_hash_route()
    {
        Assert.Equal("/#/settings", SsoRules.SanitizeReturnTo("/#/settings"));
        Assert.Equal("/#/persons?search=x", SsoRules.SanitizeReturnTo("/#/persons?search=x"));
        Assert.Equal("/#/", SsoRules.SanitizeReturnTo(null));
        Assert.Equal("/#/", SsoRules.SanitizeReturnTo("https://evil.example.com"));
        Assert.Equal("/#/", SsoRules.SanitizeReturnTo("//evil.example.com"));
        Assert.Equal("/#/", SsoRules.SanitizeReturnTo("/#/a//b"));
        Assert.Equal("/#/", SsoRules.SanitizeReturnTo("/#/a\\b"));
    }

    [Fact]
    public void Domains_are_normalized_and_validated()
    {
        Assert.Equal("example.com", SsoRules.NormalizeDomain(" Example.COM "));
        Assert.Equal(new[] { "example.com" }, SsoRules.NormalizeDomains(["example.com", "EXAMPLE.com"]));
        Assert.Empty(SsoRules.NormalizeDomains([]));
        Assert.Equal("sso.example.com", SsoRules.DomainOfEmail("sso.alice@sso.example.com"));

        foreach (var invalid in new[] { "example", "-bad.example.com", "bad-.example.com", "exa_mple.com", "a..example.com", ".example.com" })
            Assert.Equal("sso.invalid_domain", Assert.Throws<ValidationException>(() => SsoRules.NormalizeDomain(invalid)).Error.Code);

        Assert.Equal("sso.too_many_domains",
            Assert.Throws<ValidationException>(() => SsoRules.NormalizeDomains([.. Enumerable.Range(0, 21).Select(i => $"s{i}.example.com")])).Error.Code);
    }

    [Fact]
    public void Issuer_validation_checks_scheme_query_and_fragment()
    {
        Assert.Equal("https://idp.example.com", SsoRules.NormalizeIssuer(" https://idp.example.com/ ", false));
        Assert.Equal("https://idp.example.com/dex", SsoRules.NormalizeIssuer("https://idp.example.com/dex/", false));
        Assert.Equal("http://localhost:5556/dex", SsoRules.NormalizeIssuer("http://localhost:5556/dex", true));

        foreach (var (value, allowHttp) in new[] { ("http://idp.example.com", false), ("https://idp.example.com?a=b", false), ("https://idp.example.com#x", false),
                     ("relative/path", false), ("ftp://idp.example.com", false) })
            Assert.Equal("sso.invalid_issuer", Assert.Throws<ValidationException>(() => SsoRules.NormalizeIssuer(value, allowHttp)).Error.Code);
    }

    [Fact]
    public void Backchannel_rewrites_only_the_configured_prefix()
    {
        BackchannelRewrite[] rewrites = [new() { From = "http://localhost:5556", To = "http://dex:5556" }];
        Assert.Equal("http://dex:5556/dex/token", SsoRules.Rewrite("http://localhost:5556/dex/token", rewrites));
        Assert.Equal("http://dex:5556", SsoRules.Rewrite("http://localhost:5556", rewrites));
        Assert.Equal("http://localhost:55560/dex", SsoRules.Rewrite("http://localhost:55560/dex", rewrites));
        Assert.Equal("https://localhost:5556/dex", SsoRules.Rewrite("https://localhost:5556/dex", rewrites));
        Assert.Equal("http://localhost:5556.evil/dex", SsoRules.Rewrite("http://localhost:5556.evil/dex", rewrites));
    }

    [Fact]
    public void Client_secret_basic_url_encodes_the_credentials()
    {
        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(SsoRules.BasicAuthorization("reapdeep local", "s e:c")));
        Assert.Equal("reapdeep%20local:s%20e%3Ac", decoded);
    }

    [Fact]
    public void Owners_are_exempt_and_any_enforcing_organization_blocks_password_sign_in()
    {
        Assert.True(SsoRules.PasswordSignInBlocked([("editor", true)]));
        Assert.True(SsoRules.PasswordSignInBlocked([("owner", true), ("viewer", true)]));
        Assert.False(SsoRules.PasswordSignInBlocked([("owner", true)]));
        Assert.False(SsoRules.PasswordSignInBlocked([("editor", false)]));
        Assert.False(SsoRules.PasswordSignInBlocked([]));
    }

    [Fact]
    public void Enabling_a_protocol_is_blocked_only_while_the_other_is_enabled()
    {
        Assert.True(SsoRules.BlocksProtocolSwitch(true, true));
        Assert.False(SsoRules.BlocksProtocolSwitch(true, false));
        Assert.False(SsoRules.BlocksProtocolSwitch(false, true));
        Assert.False(SsoRules.BlocksProtocolSwitch(false, false));
    }

    static IdTokenResult Validate(string token, OidcSigningKey key) =>
        IdTokenValidator.Validate(token, new Dictionary<string, OidcSigningKey> { [key.Kid] = key }, Issuer, ClientId, Nonce, DateTimeOffset.UtcNow,
            TimeSpan.FromSeconds(120));

    static string UnsignedToken(string payload) => Token(Header("RS256", Kid), payload);

    static string Token(string header, string payload)
    {
        var signature = Rsa.Value.Rsa.SignData(Encoding.ASCII.GetBytes(header + "." + payload), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return header + "." + payload + "." + Base64Url(signature);
    }

    static string Header(string alg, string kid) =>
        Base64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, object> { ["alg"] = alg, ["kid"] = kid, ["typ"] = "JWT" })));

    static string Payload(DateTimeOffset now, string issuer = Issuer, object? audience = null, string? authorizedParty = null,
        DateTimeOffset? expires = null, DateTimeOffset? issued = null, string nonce = Nonce, string subject = "user-1",
        string? email = "sso.alice@sso.example.com", bool includeEmail = true, object? verified = null, bool includeVerified = true)
    {
        var claims = new Dictionary<string, object>
        {
            ["iss"] = issuer,
            ["aud"] = audience ?? ClientId,
            ["exp"] = (expires ?? now.AddMinutes(5)).ToUnixTimeSeconds(),
            ["iat"] = (issued ?? now.AddMinutes(-1)).ToUnixTimeSeconds(),
            ["nonce"] = nonce,
            ["sub"] = subject,
        };
        if (authorizedParty is not null) claims["azp"] = authorizedParty;
        if (includeEmail) claims["email"] = email ?? "";
        if (includeVerified) claims["email_verified"] = verified ?? true;
        return Base64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(claims)));
    }

    static string Base64Url(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
