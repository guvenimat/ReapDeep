using System.Net;
using System.Net.Mail;
using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Alerts;

public sealed class EmailSender(AlertOptions options)
{
    public const int MaxRecipients = 10;
    readonly string? _host = string.IsNullOrWhiteSpace(options.Smtp.Host) ? null : options.Smtp.Host;
    readonly int _port = options.Smtp.Port;
    readonly string _from = options.Smtp.From;
    readonly string? _user = string.IsNullOrWhiteSpace(options.Smtp.Username) ? null : options.Smtp.Username;
    readonly string? _password = string.IsNullOrEmpty(options.Smtp.Password) ? null : options.Smtp.Password;
    readonly bool _ssl = options.Smtp.EnableSsl;

    public bool Configured => !string.IsNullOrWhiteSpace(_host);

    public static string[] ParseRecipients(List<string>? emails)
    {
        var list = (emails ?? []).Select(e => e.Trim()).Where(e => e.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Ensure.That(list.Length is > 0 and <= MaxRecipients, AlertErrors.EmailNeedsAddresses(MaxRecipients));
        foreach (var e in list)
            Ensure.That(e.Length <= 254 && MailAddress.TryCreate(e, out var a) && a.Address == e, AlertErrors.InvalidEmailAddress(e));
        return list;
    }

    public Task<WebhookResult> SendAsync(string[] to, string payload, CancellationToken ct) =>
        SendAsync(to, JsonSerializer.Deserialize(payload, AppJsonContext.Default.EmailMessage)!, "ReapDeep alerts", ct);

    public async Task<WebhookResult> SendAsync(string[] to, EmailMessage message, string senderName, CancellationToken ct)
    {
        if (!Configured) return new WebhookResult(null, "No SMTP server is configured", false);
        using var mail = new MailMessage { From = new MailAddress(_from, senderName), Subject = OneLine(message.Subject), Body = message.Text, IsBodyHtml = false };
        foreach (var r in to) mail.To.Add(r);
        using var smtp = new SmtpClient(_host, _port) { EnableSsl = _ssl, Timeout = 10_000, DeliveryMethod = SmtpDeliveryMethod.Network };
        if (!string.IsNullOrEmpty(_user)) smtp.Credentials = new NetworkCredential(_user, _password);
        try
        {
            await smtp.SendMailAsync(mail, ct);
            return new WebhookResult(250, null, false);
        }
        catch (SmtpException e)
        {
            var code = (int)e.StatusCode;
            return new WebhookResult(code > 0 ? code : null, $"SMTP: {e.Message}", code < 500);
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            return new WebhookResult(null, $"SMTP: {e.Message}", true);
        }
    }

    public static string OneLine(string text) => string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}
