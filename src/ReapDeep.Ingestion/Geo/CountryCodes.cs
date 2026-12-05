using System.Text.Json;
using ReapDeep.Ingestion.Infrastructure;

namespace ReapDeep.Ingestion.Geo;

public static class CountryCodes
{
    public const string Property = "$country_code";

    public static string? Normalize(string? code) =>
        code is { Length: 2 } && char.IsAsciiLetter(code[0]) && char.IsAsciiLetter(code[1]) &&
        !code.Equals("ZZ", StringComparison.OrdinalIgnoreCase)
            ? code.ToUpperInvariant()
            : null;

    public static string? FromProperties(Dictionary<string, JsonElement>? properties) =>
        properties is not null && properties.TryGetValue(Property, out var value) && value.ValueKind == JsonValueKind.String
            ? Normalize(value.GetString())
            : null;

    public static JsonElement Element(string code) => JsonSerializer.SerializeToElement(code, AppJsonContext.Default.String);
}
