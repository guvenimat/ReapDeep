using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Infrastructure;
using ReapDestinations = ReapDeep.Destinations;

namespace ReapDeep.QueryApi.Alerts;

public sealed class WebhookSender : IDisposable
{
    public const int MaxUrlLength = 2000;
    readonly bool _allowPrivate;
    readonly ReapDestinations.WebhookHttpSender _sender;

    public WebhookSender(AlertOptions options)
    {
        _allowPrivate = options.AllowPrivateWebhooks;
        _sender = new ReapDestinations.WebhookHttpSender(_allowPrivate, "ReapDeep-Alerts/1.0");
    }

    public static Uri ParseUrl(string? url)
    {
        var text = Ensure.NotBlank(url, "webhook_url", MaxUrlLength);
        try
        {
            return ReapDestinations.WebhookGuard.ParseUrl(text, requireHttps: false);
        }
        catch (FormatException)
        {
            throw new ValidationException(AlertErrors.WebhookUrlMustHttpHttpsUrl);
        }
    }

    public async Task CheckDestinationAsync(Uri uri, CancellationToken ct)
    {
        var guard = await ReapDestinations.WebhookGuard.ResolveAllowedAsync(uri.Host, _allowPrivate, ct);
        if (guard.Status == ReapDestinations.WebhookGuardStatus.Private)
            throw new ValidationException(AlertErrors.WebhookUrlResolvesPrivateLocalAddress(uri.Host, guard.Address));
        if (guard.Status != ReapDestinations.WebhookGuardStatus.Allowed)
            throw new ValidationException(AlertErrors.WebhookUrlHostDoesResolve(uri.Host));
    }

    public static string Serialize(AlertWebhookPayload payload) => JsonSerializer.Serialize(payload, AppJsonContext.Default.AlertWebhookPayload);

    public async Task<WebhookResult> SendAsync(Uri uri, string secret, string payload, long alertId, long deliveryId, int attempt,
        CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(payload);
        var result = await _sender.SendAsync(uri, body, new Dictionary<string, string>
        {
            ["X-ReapDeep-Signature"] = ReapDestinations.WebhookSignature.Sign(secret, body),
            ["X-ReapDeep-Alert"] = alertId.ToString(CultureInfo.InvariantCulture),
            ["X-ReapDeep-Delivery"] = deliveryId.ToString(CultureInfo.InvariantCulture),
            ["X-ReapDeep-Attempt"] = attempt.ToString(CultureInfo.InvariantCulture),
        }, TimeSpan.FromSeconds(10), ct);
        return new WebhookResult(result.Status, result.Error, result.Retryable);
    }

    public static string Sign(string secret, byte[] body) => ReapDestinations.WebhookSignature.Hex(secret, body);

    public static bool IsPrivate(IPAddress ip) => ReapDestinations.WebhookGuard.IsPrivate(ip);

    public void Dispose() => _sender.Dispose();
}

public sealed record WebhookResult(int? Status, string? Error, bool Retryable);

public sealed class WebhookBlockedException(ApiError error) : ApiException(error);
