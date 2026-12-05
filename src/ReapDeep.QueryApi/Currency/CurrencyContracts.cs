namespace ReapDeep.QueryApi.Currency;

public sealed record CurrencySettings(string? BaseCurrency, List<CurrencyRate> Rates);
public sealed record CurrencyRate(string Currency, double Rate);
