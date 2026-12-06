using System.Security.Cryptography;
using System.Text;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;

namespace ReapDeep.QueryApi.Sso;

public static class SsoRules
{
    public const int MaxDomains = 20;
    public const int MaxIssuerLength = 2000;
    public const int MaxSubjectLength = 255;

    public static string Base64Url(ReadOnlySpan<byte> value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string NewSecret(int bytes = 32) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string SanitizeReturnTo(string? value) =>
        value is { Length: > 0 } && value.StartsWith("/#/", StringComparison.Ordinal) && !value.Contains("//", StringComparison.Ordinal) &&
        !value.Contains('\\')
            ? value
            : "/#/";

    public static string DomainOfEmail(string email)
    {
        var at = email.LastIndexOf('@');
        return at >= 0 && at < email.Length - 1 ? email[(at + 1)..] : "";
    }

    public static string NormalizeEmail(string? value)
    {
        var email = SessionService.NormalizeEmail(value ?? "");
        Ensure.That(email.Length is >= 3 and <= 254 && email.IndexOf('@') > 0 && email.IndexOf('@') < email.Length - 1, SsoErrors.InvalidEmail);
        return email;
    }

    public static string NormalizeIssuer(string? value, bool allowHttp)
    {
        var text = value?.Trim();
        Ensure.That(!string.IsNullOrEmpty(text) && text.Length <= MaxIssuerLength && Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttps || (allowHttp && uri.Scheme == Uri.UriSchemeHttp)) &&
                    !string.IsNullOrEmpty(uri.Host) && string.IsNullOrEmpty(uri.UserInfo) &&
                    string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment), SsoErrors.InvalidIssuer);
        return text!.TrimEnd('/');
    }

    public static string NormalizeDomain(string? value)
    {
        var domain = value?.Trim().ToLowerInvariant();
        Ensure.That(domain is not null && IsHostname(domain), SsoErrors.InvalidDomain);
        return domain!;
    }

    public static List<string> NormalizeDomains(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0) return [];
        Ensure.That(values.Count <= MaxDomains, SsoErrors.TooManyDomains);
        var result = new List<string>();
        foreach (var value in values)
        {
            var domain = NormalizeDomain(value);
            if (!result.Contains(domain, StringComparer.Ordinal)) result.Add(domain);
        }
        return result;
    }

    public static bool IsHostname(string value)
    {
        if (value.Length is 0 or > 253 || !value.Contains('.', StringComparison.Ordinal) || value[0] == '.' || value[^1] == '.') return false;
        foreach (var label in value.Split('.'))
        {
            if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-') return false;
            if (!label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return false;
        }
        return true;
    }

    public static string Rewrite(string url, IReadOnlyList<BackchannelRewrite> rewrites)
    {
        foreach (var rewrite in rewrites)
        {
            var from = rewrite.From.TrimEnd('/');
            var to = rewrite.To.TrimEnd('/');
            if (from.Length == 0 || to.Length == 0) continue;
            if (url.Equals(from, StringComparison.Ordinal)) return to;
            if (url.StartsWith(from + "/", StringComparison.Ordinal)) return to + url[from.Length..];
        }
        return url;
    }

    public static string BasicAuthorization(string clientId, string clientSecret) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Uri.EscapeDataString(clientId)}:{Uri.EscapeDataString(clientSecret)}"));

    public static bool PasswordSignInBlocked(IEnumerable<(string Role, bool Enforced)> memberships) =>
        memberships.Any(m => m.Enforced && m.Role != Roles.Owner);

    public static bool BlocksProtocolSwitch(bool requestedEnabled, bool otherProtocolEnabled) => requestedEnabled && otherProtocolEnabled;
}
