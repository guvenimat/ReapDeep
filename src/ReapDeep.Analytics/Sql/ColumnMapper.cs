using System.Collections.Frozen;
using System.Text.RegularExpressions;
using ReapDeep.Analytics;

namespace ReapDeep.Analytics.Sql;

public static partial class ColumnMapper
{
    public static readonly string[] EventColumnList =
    [
        "session_id", "ip",
        "current_url", "host", "pathname", "referrer", "referring_domain",
        "utm_source", "utm_medium", "utm_campaign", "utm_term", "utm_content",
        "browser", "browser_version", "os", "os_version", "device_type", "screen_width", "screen_height",
        "lib", "lib_version", "item_id",
    ];
    public static readonly FrozenSet<string> EventColumns = EventColumnList.ToFrozenSet();

    [GeneratedRegex(@"^[\p{L}\p{N}_$][\p{L}\p{N}_$\-. ]{0,199}$")]
    private static partial Regex KeyPattern();

    public static bool IsValid(string property) => !string.IsNullOrEmpty(property) && KeyPattern().IsMatch(property);

    public static string Validate(string property)
    {
        if (!IsValid(property))
            throw new ValidationException(QueryErrors.InvalidPropertyName(property));
        return property;
    }

    public static string GroupKey(SqlBuilder b, string groupType, string eventAlias = "e")
    {
        Groups.GroupRules.ValidateType(groupType);
        return $"get_json_string({eventAlias}.properties, {b.P(GroupJsonPath(groupType))})";
    }

    public static string Expression(SqlBuilder b, string? scope, string property)
    {
        Validate(property);
        switch (scope ?? "event")
        {
            case "person":
                b.RequirePersons();
                return $"get_json_string(p.properties, {b.P(JsonPath(property))})";
            case "event":
                var column = property.TrimStart('$');
                if (EventColumns.Contains(column)) return "e." + column;
                return $"get_json_string(e.properties, {b.P(JsonPath(property))})";
            default:
                throw new ValidationException(QueryErrors.InvalidScopeEventPerson(scope));
        }
    }

    public static string JsonPath(string key) => $"$.\"{key}\"";

    static string GroupJsonPath(string groupType) => $"$.\"{Groups.GroupRules.Property}\".\"{groupType}\"";
}
