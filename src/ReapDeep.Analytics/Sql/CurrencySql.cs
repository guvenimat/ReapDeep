namespace ReapDeep.Analytics.Sql;

public static class CurrencySql
{
    public const string LowCardinalityOffHint = "/*+ SET_VAR(cbo_json_v2_dict_opt=false) */ ";

    public static string Factor(SqlBuilder b, CurrencyConversion? conversion)
    {
        if (conversion is null) return "1";
        var currency = ColumnMapper.Expression(b, "event", RfmSql.CurrencyProperty);
        var normalized = $"COALESCE(UPPER(TRIM({currency})), '')";
        var parts = new List<string>
        {
            "WHEN '' THEN 1",
            $"WHEN {b.P(conversion.BaseCurrency)} THEN 1",
        };
        foreach (var (code, rate) in conversion.Rates)
            parts.Add($"WHEN {b.P(code)} THEN {b.P(rate)}");
        return $"CASE {normalized} {string.Join(" ", parts)} ELSE 0 END";
    }
}
