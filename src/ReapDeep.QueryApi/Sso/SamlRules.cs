using System.Security.Cryptography.X509Certificates;
using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Sso;

public static class SamlRules
{
    public const int MaxEntityIdLength = 1024;
    const int MaxCertificateLength = 100_000;

    public static string NormalizeEntityId(string? value)
    {
        var text = value?.Trim();
        Ensure.That(text is { Length: >= 1 and <= MaxEntityIdLength }, SsoErrors.InvalidIdpEntityId);
        return text!;
    }

    public static string NormalizeSsoUrl(string? value, bool allowHttp)
    {
        var text = value?.Trim();
        Ensure.That(!string.IsNullOrEmpty(text) && Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttps || (allowHttp && uri.Scheme == Uri.UriSchemeHttp)) &&
                    !string.IsNullOrEmpty(uri.Host) && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment),
            SsoErrors.InvalidIdpSsoUrl);
        return text!;
    }

    public static string NormalizeCertificate(string? value)
    {
        var text = value?.Trim();
        Ensure.That(!string.IsNullOrEmpty(text) && text.Length <= MaxCertificateLength, SsoErrors.InvalidCertificate);
        var base64 = text!
            .Replace("-----BEGIN CERTIFICATE-----", "", StringComparison.Ordinal)
            .Replace("-----END CERTIFICATE-----", "", StringComparison.Ordinal);
        base64 = string.Concat(base64.Where(character => !char.IsWhiteSpace(character)));
        byte[] der;
        try
        {
            der = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            throw new ValidationException(SsoErrors.InvalidCertificate);
        }

        using var certificate = TryLoadCertificate(der);
        Ensure.That(certificate is not null, SsoErrors.InvalidCertificate);
        Ensure.That(certificate!.NotAfter.ToUniversalTime() > DateTime.UtcNow, SsoErrors.ExpiredCertificate);
        using var rsa = certificate.GetRSAPublicKey();
        Ensure.That(rsa is { KeySize: >= 2048 }, SsoErrors.WeakCertificateKey);
        return Convert.ToBase64String(certificate.RawData);
    }

    public static X509Certificate2 LoadCertificate(string normalizedBase64) =>
        X509CertificateLoader.LoadCertificate(Convert.FromBase64String(normalizedBase64));

    public static X509Certificate2? TryLoadCertificate(string? normalizedBase64)
    {
        if (string.IsNullOrWhiteSpace(normalizedBase64)) return null;
        try
        {
            return X509CertificateLoader.LoadCertificate(Convert.FromBase64String(normalizedBase64));
        }
        catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    public static (string? Subject, DateTimeOffset? NotAfter) DescribeCertificate(string? normalizedBase64)
    {
        using var certificate = TryLoadCertificate(normalizedBase64);
        return certificate is null ? (null, null) : (certificate.Subject, certificate.NotAfter.ToUniversalTime());
    }

    static X509Certificate2? TryLoadCertificate(byte[] der)
    {
        try
        {
            return X509CertificateLoader.LoadCertificate(der);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }
}
