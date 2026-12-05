using ReapDeep.Analytics;
using ReapDeep.Analytics.Groups;

namespace ReapDeep.QueryApi.Groups;

public static class GroupApiErrors
{
    public static readonly ApiError TypeRequired = new("group.type_required", "type is required");

    public static readonly ApiError KeyRequired = new("group.key_required", "key is required");

    public static ApiError InvalidCursor(object? cursor) =>
        new("group.invalid_cursor", $"Invalid cursor: '{cursor}'");

    public static readonly ApiError TypeAlreadyDeleted = new("group.type_already_deleted", "The group type is already deleted");

    public static readonly ApiError TypeNotDeleted = new("group.type_not_deleted", "The group type is not deleted");

    public static ApiError TypeLimitReached(object? max) => GroupErrors.TypeLimitReached(max);
}
