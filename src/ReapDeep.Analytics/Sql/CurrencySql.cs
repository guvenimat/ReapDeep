namespace ReapDeep.Analytics.Sql;

public static class CurrencySql
{
    public static string Factor(SqlBuilder b, CurrencyConversion? conversion)
    {
        if (conversion is null) return "1";
        var currency = ColumnMapper.Expression(b, "event", RfmSql.CurrencyProperty);
        var normalized = $"UPPER(TRIM({currency}))";
        var parts = new List<string>
        {
            $"WHEN COALESCE({normalized}, '') IN ('', {b.P(conversion.BaseCurrency)}) THEN 1",
        };
        foreach (var (code, rate) in conversion.Rates)
            parts.Add($"WHEN {normalized} = {b.P(code)} THEN {b.P(rate)}");
        return $"CASE {string.Join(" ", parts)} ELSE 0 END";
    }
}
