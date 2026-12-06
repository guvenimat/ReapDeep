using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ReapDeep.QueryApi.Sso;

public enum IdTokenFailure
{
    None,
    Malformed,
    AlgorithmNotAllowed,
    KeyNotFound,
    SignatureInvalid,
    IssuerMismatch,
    AudienceMismatch,
    AzpMismatch,
    Expired,
    IssuedInFuture,
    NonceMismatch,
    SubjectInvalid,
    EmailMissing,
    EmailNotVerified,
}

public sealed record IdTokenClaims(string Subject, string Email, string? Name);

public sealed record IdTokenResult(IdTokenFailure Failure, IdTokenClaims? Claims);

public sealed class OidcSigningKey
{
    public required string Kty { get; init; }
    public string? Alg { get; init; }
    public string? Use { get; init; }
    public required string Kid { get; init; }
    public RSAParameters Rsa { get; init; }
    public ECParameters Ec { get; init; }
}

public static class IdTokenValidator
{
    public static IdTokenResult Validate(string token, IReadOnlyDictionary<string, OidcSigningKey> keys, string issuer, string clientId, string nonce,
        DateTimeOffset now, TimeSpan skew)
    {
        var parts = token.Split('.');
        if (parts.Length != 3 || parts[0].Length == 0 || parts[1].Length == 0) return Fail(IdTokenFailure.Malformed);

        string alg;
        string kid;
        try
        {
            using var header = JsonDocument.Parse(Base64UrlDecode(parts[0]));
            var root = header.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("alg", out var algValue) || algValue.ValueKind != JsonValueKind.String)
                return Fail(IdTokenFailure.Malformed);
            alg = algValue.GetString()!;
            kid = root.TryGetProperty("kid", out var kidValue) && kidValue.ValueKind == JsonValueKind.String ? kidValue.GetString() ?? "" : "";
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return Fail(IdTokenFailure.Malformed);
        }

        if (alg is not ("RS256" or "ES256")) return Fail(IdTokenFailure.AlgorithmNotAllowed);
        if (kid.Length == 0 || !keys.TryGetValue(kid, out var key)) return Fail(IdTokenFailure.KeyNotFound);
        if (key.Alg is not null && key.Alg != alg) return Fail(IdTokenFailure.KeyNotFound);
        if (key.Use is not null && key.Use != "sig") return Fail(IdTokenFailure.KeyNotFound);

        byte[] signature;
        try
        {
            signature = Base64UrlDecode(parts[2]);
        }
        catch (FormatException)
        {
            return Fail(IdTokenFailure.SignatureInvalid);
        }
        var input = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
        if (!Verify(key, alg, input, signature)) return Fail(IdTokenFailure.SignatureInvalid);

        JsonElement payload;
        try
        {
            using var claims = JsonDocument.Parse(Base64UrlDecode(parts[1]));
            payload = claims.RootElement.Clone();
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return Fail(IdTokenFailure.Malformed);
        }
        if (payload.ValueKind != JsonValueKind.Object) return Fail(IdTokenFailure.Malformed);
        if (!payload.TryGetProperty("iss", out var iss) || iss.ValueKind != JsonValueKind.String || iss.GetString() != issuer)
            return Fail(IdTokenFailure.IssuerMismatch);

        var audience = AudienceFailure(payload, clientId);
        if (audience is not null) return Fail(audience.Value);

        if (!payload.TryGetProperty("exp", out var exp) || !exp.TryGetInt64(out var expires) ||
            expires <= now.Subtract(skew).ToUnixTimeSeconds()) return Fail(IdTokenFailure.Expired);
        if (!payload.TryGetProperty("iat", out var iat) || !iat.TryGetInt64(out var issued) ||
            issued > now.Add(skew).ToUnixTimeSeconds()) return Fail(IdTokenFailure.IssuedInFuture);
        if (!payload.TryGetProperty("nonce", out var nonceValue) || nonceValue.ValueKind != JsonValueKind.String || nonceValue.GetString() != nonce)
            return Fail(IdTokenFailure.NonceMismatch);

        if (!payload.TryGetProperty("sub", out var sub) || sub.ValueKind != JsonValueKind.String ||
            sub.GetString() is not { Length: > 0 and <= SsoRules.MaxSubjectLength } subject) return Fail(IdTokenFailure.SubjectInvalid);

        if (!payload.TryGetProperty("email", out var emailValue) || emailValue.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(emailValue.GetString())) return Fail(IdTokenFailure.EmailMissing);
        if (!payload.TryGetProperty("email_verified", out var verified) || !IsVerified(verified)) return Fail(IdTokenFailure.EmailNotVerified);

        var name = payload.TryGetProperty("name", out var nameValue) && nameValue.ValueKind == JsonValueKind.String ? nameValue.GetString() : null;
        return new IdTokenResult(IdTokenFailure.None, new IdTokenClaims(subject, emailValue.GetString()!, name));
    }

    static IdTokenFailure? AudienceFailure(JsonElement payload, string clientId)
    {
        if (!payload.TryGetProperty("aud", out var aud)) return IdTokenFailure.AudienceMismatch;
        if (aud.ValueKind == JsonValueKind.String) return aud.GetString() == clientId ? null : IdTokenFailure.AudienceMismatch;
        if (aud.ValueKind != JsonValueKind.Array) return IdTokenFailure.AudienceMismatch;

        var count = 0;
        var contains = false;
        foreach (var entry in aud.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.String) return IdTokenFailure.AudienceMismatch;
            count++;
            if (entry.GetString() == clientId) contains = true;
        }
        if (count == 0 || !contains) return IdTokenFailure.AudienceMismatch;
        if (count <= 1) return null;
        return payload.TryGetProperty("azp", out var azp) && azp.ValueKind == JsonValueKind.String && azp.GetString() == clientId
            ? null
            : IdTokenFailure.AzpMismatch;
    }

    static bool IsVerified(JsonElement value) =>
        value.ValueKind == JsonValueKind.True ||
        value.ValueKind == JsonValueKind.String && string.Equals(value.GetString(), "true", StringComparison.OrdinalIgnoreCase);

    static bool Verify(OidcSigningKey key, string alg, byte[] input, byte[] signature)
    {
        try
        {
            if (alg == "RS256")
            {
                if (key.Kty != "RSA" || key.Rsa.Modulus is null || key.Rsa.Exponent is null || signature.Length == 0) return false;
                using var rsa = RSA.Create();
                rsa.ImportParameters(key.Rsa);
                return rsa.VerifyData(input, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }

            if (key.Kty != "EC" || key.Ec.Q.X is null || key.Ec.Q.Y is null || signature.Length != 64) return false;
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportParameters(key.Ec);
            return ecdsa.VerifyData(input, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    public static byte[] Base64UrlDecode(string value)
    {
        var text = value.Replace('-', '+').Replace('_', '/');
        text = (text.Length % 4) switch
        {
            0 => text,
            2 => text + "==",
            3 => text + "=",
            _ => throw new FormatException("Invalid base64url"),
        };
        return Convert.FromBase64String(text);
    }

    static IdTokenResult Fail(IdTokenFailure failure) => new(failure, null);
}
