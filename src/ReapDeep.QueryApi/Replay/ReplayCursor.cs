using System.Text;
using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Replay;

public readonly record struct ReplayCursor(DateTime StartedAt, string SessionId)
{
    public string Encode() =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{StartedAt:O}|{SessionId}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static ReplayCursor Decode(string value)
    {
        try
        {
            var padded = value.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            var split = text.IndexOf('|');
            if (split <= 0 || !DateTime.TryParse(text[..split], null, System.Globalization.DateTimeStyles.RoundtripKind, out var startedAt))
                throw new ValidationException(ReplayErrors.InvalidCursor);
            return new ReplayCursor(startedAt.ToUniversalTime(), text[(split + 1)..]);
        }
        catch (FormatException)
        {
            throw new ValidationException(ReplayErrors.InvalidCursor);
        }
    }
}
