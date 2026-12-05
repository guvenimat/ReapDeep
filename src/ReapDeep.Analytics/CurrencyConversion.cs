namespace ReapDeep.Analytics;

public sealed record CurrencyConversion(string BaseCurrency, IReadOnlyList<(string Currency, double Rate)> Rates)
{
    public IReadOnlyList<string> Unconverted(IEnumerable<string> currencies)
    {
        var rated = Rates.Select(r => r.Currency).ToHashSet(StringComparer.Ordinal);
        return currencies
            .Select(Normalize)
            .Where(c => c.Length > 0 && c != BaseCurrency && !rated.Contains(c))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    public static string Normalize(string? currency) => (currency ?? "").Trim().ToUpperInvariant();
}
