using System.Text.RegularExpressions;

namespace ReapDeep.Analytics.Privacy;

public enum SensitiveKind
{
    Email,
    Phone,
    NationalId,
    Card,
}

public static partial class SensitiveDataRules
{
    public const int MinLength = 5;
    public const int MaxLength = 256;
    public const string NotificationKind = "sensitive_data";

    public static string KindName(SensitiveKind kind) => kind switch
    {
        SensitiveKind.Email => "email",
        SensitiveKind.Phone => "phone",
        SensitiveKind.NationalId => "national_id",
        _ => "card",
    };

    static readonly char[] Separators = [' ', '\t', '\r', '\n', ',', ';', ':', '(', ')', '[', ']', '<', '>', '"', '\'', '|'];

    public static SensitiveKind? Classify(string value)
    {
        if (value.Length is < MinLength or > MaxLength) return null;
        var hasAt = false;
        var digits = 0;
        foreach (var c in value)
        {
            if (c == '@') hasAt = true;
            if (char.IsAsciiDigit(c) && digits < 10) digits++;
        }

        if (hasAt && HasEmail(value)) return SensitiveKind.Email;
        if (digits < 10) return null;
        if (HasPhone(value)) return SensitiveKind.Phone;
        if (HasNationalId(value)) return SensitiveKind.NationalId;
        if (HasCard(value)) return SensitiveKind.Card;
        return null;
    }

    static bool HasEmail(string value)
    {
        foreach (var raw in value.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var token = raw.TrimEnd('.');
            if (EmailPattern().IsMatch(token)) return true;
        }
        return false;
    }

    static bool HasPhone(string value)
    {
        var compact = value
            .Where(c => c is not ' ' and not '-' and not '.' and not '(' and not ')')
            .ToArray();
        return PhonePattern().IsMatch(new string(compact));
    }

    static bool HasNationalId(string value)
    {
        foreach (Match match in NationalIdPattern().Matches(value))
            if (ValidNationalId(match.Value)) return true;
        return false;
    }

    static bool HasCard(string value)
    {
        var compact = value.Where(c => c is not ' ' and not '-').ToArray();
        foreach (Match match in CardPattern().Matches(new string(compact)))
            if (ValidLuhn(match.Value)) return true;
        return false;
    }

    public static bool ValidNationalId(string value)
    {
        if (value.Length != 11 || value[0] == '0') return false;
        foreach (var c in value)
            if (!char.IsAsciiDigit(c)) return false;
        var odd = 0;
        var even = 0;
        for (var i = 0; i < 9; i += 2) odd += value[i] - '0';
        for (var i = 1; i < 8; i += 2) even += value[i] - '0';
        var tenth = ((odd * 7 - even) % 10 + 10) % 10;
        if (value[9] - '0' != tenth) return false;
        var sum = 0;
        for (var i = 0; i < 10; i++) sum += value[i] - '0';
        return value[10] - '0' == sum % 10;
    }

    public static bool ValidLuhn(string value)
    {
        if (value.Length is < 13 or > 19) return false;
        var sum = 0;
        var doubleDigit = false;
        for (var i = value.Length - 1; i >= 0; i--)
        {
            if (!char.IsAsciiDigit(value[i])) return false;
            var digit = value[i] - '0';
            if (doubleDigit)
            {
                digit *= 2;
                if (digit > 9) digit -= 9;
            }
            sum += digit;
            doubleDigit = !doubleDigit;
        }
        return sum % 10 == 0;
    }

    [GeneratedRegex(@"^[^@\s]{1,64}@[^@\s]+\.[A-Za-z]{2,}$")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"(?<!\d)(?:\+\d{10,15}|0\d{10})(?!\d)")]
    private static partial Regex PhonePattern();

    [GeneratedRegex(@"(?<!\d)\d{11}(?!\d)")]
    private static partial Regex NationalIdPattern();

    [GeneratedRegex(@"(?<!\d)\d{13,19}(?!\d)")]
    private static partial Regex CardPattern();
}
