using System.Globalization;
using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Currency;

public static class CurrencyErrors
{
    public static readonly ApiError InvalidBaseCurrency =
        new("currency.invalid_base_currency", "base_currency must be three letters (A-Z)", "base_currency");

    public static ApiError InvalidCurrency(int index) =>
        new("currency.invalid_currency", $"rates[{index}].currency must be three letters (A-Z)", $"rates[{index}].currency");

    public static ApiError InvalidRate(int index) =>
        new("currency.invalid_rate",
            $"rates[{index}].rate must be between {CurrencyRules.MinRate.ToString("0.######", CultureInfo.InvariantCulture)} and {CurrencyRules.MaxRate.ToString("0.######", CultureInfo.InvariantCulture)}",
            $"rates[{index}].rate");

    public static ApiError DuplicateCurrency(object? currency) =>
        new("currency.duplicate_currency", $"Duplicate currency: {currency}", "rates");

    public static ApiError BaseCurrencyHasRate(object? currency) =>
        new("currency.base_currency_rate", $"base_currency {currency} cannot have a rate", "rates");

    public static ApiError TooManyRates(object? max) =>
        new("currency.too_many_rates", $"rates can contain at most {max} currencies", "rates");
}
