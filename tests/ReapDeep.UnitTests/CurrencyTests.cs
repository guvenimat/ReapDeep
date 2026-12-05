using ReapDeep.Analytics;
using ReapDeep.Analytics.Experiments;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Currency;

namespace ReapDeep.UnitTests;

public class CurrencyRulesTests
{
    static CurrencySettings Settings(string? baseCurrency, params (string Currency, double Rate)[] rates) =>
        new(baseCurrency, rates.Select(r => new CurrencyRate(r.Currency, r.Rate)).ToList());

    [Fact]
    public void Codes_are_trimmed_uppercased_and_sorted()
    {
        var normalized = CurrencyRules.Normalize(Settings(" eur ", (" usd ", 0.9), ("gbp", 1.2)));

        Assert.Equal("EUR", normalized.BaseCurrency);
        Assert.Equal(["GBP", "USD"], normalized.Rates.Select(r => r.Currency));
        Assert.Equal([1.2, 0.9], normalized.Rates.Select(r => r.Rate));
    }

    [Fact]
    public void Empty_base_turns_conversion_off_and_keeps_rates()
    {
        var normalized = CurrencyRules.Normalize(Settings(" ", ("USD", 0.9)));

        Assert.Null(normalized.BaseCurrency);
        Assert.Single(normalized.Rates);
        Assert.Null(CurrencyRules.Conversion(normalized));
        Assert.Null(CurrencyRules.CacheKey(normalized));
    }

    [Fact]
    public void Invalid_input_uses_the_currency_error_catalog()
    {
        AssertCode("currency.invalid_base_currency", () => CurrencyRules.Normalize(Settings("EURO")));
        AssertCode("currency.invalid_currency", () => CurrencyRules.Normalize(Settings("EUR", ("EURO", 1))));
        AssertCode("currency.invalid_rate", () => CurrencyRules.Normalize(Settings("EUR", ("USD", 0))));
        AssertCode("currency.invalid_rate", () => CurrencyRules.Normalize(Settings("EUR", ("USD", double.NaN))));
        AssertCode("currency.invalid_rate", () => CurrencyRules.Normalize(Settings("EUR", ("USD", double.PositiveInfinity))));
        AssertCode("currency.invalid_rate", () => CurrencyRules.Normalize(Settings("EUR", ("USD", 1e-7))));
        AssertCode("currency.invalid_rate", () => CurrencyRules.Normalize(Settings("EUR", ("USD", 1e10))));
        AssertCode("currency.duplicate_currency", () => CurrencyRules.Normalize(Settings("EUR", ("USD", 1), (" usd ", 2))));
        AssertCode("currency.base_currency_rate", () => CurrencyRules.Normalize(Settings("EUR", ("EUR", 1))));
    }

    [Fact]
    public void Rate_error_names_the_stored_bounds()
    {
        var error = Assert.Throws<ValidationException>(() => CurrencyRules.Normalize(Settings("EUR", ("USD", 1e10)))).Error;

        Assert.Equal("currency.invalid_rate", error.Code);
        Assert.Equal("rates[0].rate must be between 0.000001 and 1000000000", error.Message);
    }

    [Fact]
    public void Rates_at_the_boundaries_are_accepted()
    {
        var normalized = CurrencyRules.Normalize(Settings("EUR", ("USD", CurrencyRules.MinRate), ("GBP", CurrencyRules.MaxRate)));

        Assert.Equal([CurrencyRules.MaxRate, CurrencyRules.MinRate], normalized.Rates.Select(r => r.Rate));
    }

    [Fact]
    public void More_than_fifty_rates_are_rejected()
    {
        var rates = Enumerable.Range(0, CurrencyRules.MaxRates + 1).Select(i => Code(i)).Select(c => (c, 1.0)).ToArray();

        AssertCode("currency.too_many_rates", () => CurrencyRules.Normalize(Settings("TRY", rates)));
    }

    [Fact]
    public void Conversion_and_cache_key_follow_the_sorted_rates()
    {
        var a = CurrencyRules.Normalize(Settings("EUR", ("USD", 0.9), ("GBP", 1.2)));
        var b = CurrencyRules.Normalize(Settings("EUR", ("GBP", 1.2), ("USD", 0.9)));
        var changed = CurrencyRules.Normalize(Settings("EUR", ("USD", 1.1), ("GBP", 1.2)));

        Assert.Equal(CurrencyRules.CacheKey(a), CurrencyRules.CacheKey(b));
        Assert.NotEqual(CurrencyRules.CacheKey(a), CurrencyRules.CacheKey(changed));
        Assert.Equal(["GBP", "USD"], CurrencyRules.Conversion(a)!.Rates.Select(r => r.Currency));
    }

    [Fact]
    public void Unconverted_lists_currencies_without_a_rate()
    {
        var conversion = new CurrencyConversion("EUR", [("USD", 0.9)]);

        Assert.Equal(["GBP"], conversion.Unconverted([" usd ", "gbp", "", null!, "EUR"]));
        Assert.Empty(conversion.Unconverted(["EUR", "USD"]));
    }

    static void AssertCode(string code, Action action) =>
        Assert.Equal(code, Assert.Throws<ValidationException>(action).Error.Code);

    static string Code(int index) => new([(char)('A' + index / 26 / 26 % 26), (char)('A' + index / 26 % 26), (char)('A' + index % 26)]);
}

public class CurrencySqlTests
{
    const long Project = 42;
    static readonly DateTime Now = new(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc);
    static readonly CurrencyConversion Conversion = new("EUR", [("GBP", 1.2), ("USD", 0.9)]);

    static SqlBuilder Builder() => new(Project, Now.AddDays(-365), Now);

    [Fact]
    public void No_conversion_is_the_literal_one_and_adds_no_parameters()
    {
        var b = Builder();
        var count = b.Parameters.Count;

        Assert.Equal("1", CurrencySql.Factor(b, null));
        Assert.Equal(count, b.Parameters.Count);
    }

    [Fact]
    public void Factors_use_parameters_for_every_code_and_rate()
    {
        var b = Builder();
        var factor = CurrencySql.Factor(b, Conversion);

        Assert.StartsWith("CASE WHEN COALESCE(UPPER(TRIM(", factor);
        Assert.Contains("IN ('', @p", factor);
        Assert.DoesNotContain("EUR", factor);
        Assert.DoesNotContain("USD", factor);
        Assert.DoesNotContain("0.9", factor);
        Assert.Contains(b.Parameters, p => p.Value as string == "EUR");
        Assert.Contains(b.Parameters, p => p.Value as string == "USD");
        Assert.Contains(b.Parameters, p => p.Value is double d && d == 0.9);
    }

    [Fact]
    public void Report_multiplies_money_inside_the_existing_aggregate_and_keeps_scores()
    {
        var q = RfmSql.Report(Builder(), "purchase", "amount", Now, Conversion);

        Assert.Contains("* CASE WHEN COALESCE(UPPER(TRIM(", q.Sql);
        Assert.Contains("SUM(IF(", q.Sql);
        Assert.Contains("COUNT(DISTINCT IF(o.ts IS NULL, NULL, o.ok)) AS f", q.Sql);
        Assert.Contains("LEAST(5, 1 + FLOOR(5 * (RANK() OVER (ORDER BY pp.f) - 1) / COUNT(*) OVER ())) AS fs", q.Sql);
        Assert.Contains("LEAST(5, 1 + FLOOR(5 * (RANK() OVER (ORDER BY pp.last_ts) - 1) / COUNT(*) OVER ())) AS r", q.Sql);
        Assert.DoesNotContain("USD", q.Sql);
        Assert.DoesNotContain("0.9", q.Sql);
    }

    [Fact]
    public void Null_conversion_keeps_the_previous_report_sql()
    {
        var converted = RfmSql.Report(Builder(), "purchase", "amount", Now, null);
        var plain = RfmSql.Report(Builder(), "purchase", "amount", Now);

        Assert.Equal(plain.Sql, converted.Sql);
        Assert.Equal(plain.Parameters, converted.Parameters);
        Assert.DoesNotContain("CASE", plain.Sql);
    }

    [Fact]
    public void Person_rfm_converts_too()
    {
        var q = RfmSql.Person(Project, "purchase", "amount", 365, Now, "user-1", Conversion);

        Assert.Contains("* CASE WHEN COALESCE(UPPER(TRIM(", q.Sql);
        Assert.Contains("s WHERE s.person = @p", q.Sql);
    }

    [Fact]
    public void Revenue_experiments_convert_the_outcome_amount()
    {
        var metric = new ExperimentMetric(MetricKinds.Revenue, "purchase", Property: "amount");
        var q = ExperimentSql.Build(Builder(), "flag", ["control", "test"], metric, Conversion);

        Assert.Contains("* CASE WHEN COALESCE(UPPER(TRIM(", q.Sql);
        Assert.Contains("SUM(m.amount) AS value", q.Sql);
        Assert.DoesNotContain("USD", q.Sql);
        Assert.DoesNotContain("0.9", q.Sql);
    }

    [Fact]
    public void Conversion_does_not_touch_non_revenue_experiments()
    {
        var metric = new ExperimentMetric(MetricKinds.Conversion, "purchase");
        var q = ExperimentSql.Build(Builder(), "flag", ["control", "test"], metric, Conversion);

        Assert.DoesNotContain("CASE WHEN", q.Sql);
        Assert.DoesNotContain("UPPER(TRIM", q.Sql);
    }
}
