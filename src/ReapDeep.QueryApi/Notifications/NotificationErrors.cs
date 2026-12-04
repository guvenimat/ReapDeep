using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Notifications;

public static class NotificationErrors
{
    public static ApiError UnknownNotificationKind(object? kind) =>
        new("notification.unknown_notification_kind", $"Unknown notification kind: {kind}");

    public static readonly ApiError EnabledRequired = new("notification.enabled_required", "enabled is required");
}
