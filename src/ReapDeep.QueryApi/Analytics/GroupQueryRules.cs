using ReapDeep.Analytics;
using ReapDeep.Analytics.Groups;

namespace ReapDeep.QueryApi.Analytics;

public static class GroupQueryRules
{
    public static void EnsureNoGroupOptions(IEnumerable<Filter>? filters, Breakdown? breakdown, string feature)
    {
        if ((filters?.Any(f => f.Scope == "group") ?? false) || breakdown?.Scope == "group")
            throw new ValidationException(GroupErrors.GroupAnalyticsNotSupported(feature));
    }

    public static string? GroupType(string? type, string feature)
    {
        if (string.IsNullOrWhiteSpace(type)) return null;
        GroupRules.ValidateType(type);
        return type;
    }

    public static IEnumerable<string> Types(IEnumerable<Filter>? filters, Breakdown? breakdown, string? extra = null)
    {
        if (extra is not null) yield return extra;
        foreach (var type in filters?.Where(f => f.Scope == "group").Select(f => f.GroupType).OfType<string>() ?? [])
            yield return type;
        if (breakdown?.Scope == "group" && breakdown.GroupType is not null) yield return breakdown.GroupType;
    }
}
