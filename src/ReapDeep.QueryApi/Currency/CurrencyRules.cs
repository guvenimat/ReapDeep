using System.Globalization;
using System.Text.RegularExpressions;
using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Currency;

public static partial class CurrencyRules
{
    public const int MaxRates = 50;
    public const double MinRate = 0.000001;
    public const double MaxRate = 1_000_000_000;

    public static CurrencySettings Normalize(CurrencySettings? settings)
    {
        var baseCurrency = NormalizeBase(settings?.BaseCurrency);
        var source = settings?.Rates ?? [];
        Ensure.That(source.Count <= MaxRates, CurrencyErrors.TooManyRates(MaxRates));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var rates = new List<CurrencyRate>(source.Count);
        for (var i = 0; i < source.Count; i++)
        {
            var rate = source[i];
            var code = NormalizeCode(rate.Currency);
            Ensure.That(CodePattern().IsMatch(code), CurrencyErrors.InvalidCurrency(i));
            Ensure.That(double.IsFinite(rate.Rate) && rate.Rate >= MinRate && rate.Rate <= MaxRate, CurrencyErrors.InvalidRate(i));
            Ensure.That(seen.Add(code), CurrencyErrors.DuplicateCurrency(code));
            Ensure.That(baseCurrency is null || code != baseCurrency, CurrencyErrors.BaseCurrencyHasRate(code));
            rates.Add(new CurrencyRate(code, rate.Rate));
        }
        rates.Sort((a, b) => string.CompareOrdinal(a.Currency, b.Currency));
        return new CurrencySettings(baseCurrency, rates);
    }

    public static CurrencyConversion? Conversion(CurrencySettings? settings) =>
        settings?.BaseCurrency is { } baseCurrency
            ? new CurrencyConversion(baseCurrency, settings.Rates
                .OrderBy(r => r.Currency, StringComparer.Ordinal)
                .Select(r => (r.Currency, r.Rate)).ToList())
            : null;

    public static string? CacheKey(CurrencySettings? settings) =>
        settings?.BaseCurrency is { } baseCurrency
            ? baseCurrency + "|" + string.Join(",", settings.Rates
                .OrderBy(r => r.Currency, StringComparer.Ordinal)
                .Select(r => r.Currency + ":" + r.Rate.ToString("R", CultureInfo.InvariantCulture)))
            : null;

    static string? NormalizeBase(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var code = NormalizeCode(value);
        Ensure.That(CodePattern().IsMatch(code), CurrencyErrors.InvalidBaseCurrency);
        return code;
    }

    static string NormalizeCode(string? value) => (value ?? "").Trim().ToUpperInvariant();

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CodePattern();
}
