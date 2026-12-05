namespace ReapDeep.Analytics.Groups;

public static class GroupErrors
{
    public static ApiError InvalidType(object? type) =>
        new("group.invalid_type", $"Invalid group type: '{type}'");

    public static ApiError InvalidKey() =>
        new("group.invalid_key", "The group key must be a non-empty string of at most 200 UTF-8 bytes");

    public static ApiError TypeNotFound(object? type) =>
        new("group.type_not_found", $"Group type not found: '{type}'");

    public static ApiError GroupNotFound(object? type, object? key) =>
        new("group.not_found", $"Group not found: '{type}/{key}'");

    public static ApiError TypeLimitReached(object? max) =>
        new("group.type_limit_reached", $"At most {max} group types are allowed");

    public static ApiError TypeDeleted(object? type) =>
        new("group.type_deleted", $"Group type is deleted: '{type}'");

    public static readonly ApiError GroupFunnelDrilldownUnsupported =
        new("group.funnel_drilldown_unsupported", "Person drill-down is not supported for group funnels");

    public static ApiError GroupAnalyticsNotSupported(object? feature) =>
        new("group.analytics_not_supported", $"Group filters and breakdowns are not supported for {feature}");

    public static readonly ApiError TypeRequiredForGroupScope =
        new("group.type_required_for_scope", "A group scope requires a group_type");

    public static readonly ApiError TypeOnlyForGroupScope =
        new("group.type_only_for_scope", "group_type is only allowed with a group scope");
}
