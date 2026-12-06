using Dapper;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Notifications;

public static class NotificationKinds
{
    public const string AlertFired = "alert_fired";
    public const string AlertResolved = "alert_resolved";
    public const string AlertError = "alert_error";
    public const string Note = "note";
    public const string ExperimentResult = "experiment_result";
    public const string SensitiveData = ReapDeep.Analytics.Privacy.SensitiveDataRules.NotificationKind;

    public static readonly string[] All = [AlertFired, AlertResolved, AlertError, Note, ExperimentResult, SensitiveData];
}

public sealed record Notification(long Id, string Kind, string Title, string Body, string Link, DateTime CreatedAt, bool Unread);
public sealed record NotificationsResponse(List<Notification> Notifications, int Unread);
public sealed record NotificationPreference(string Kind, bool Enabled);
public sealed record NotificationPreferencesResponse(List<NotificationPreference> Preferences);
public sealed record NotificationPreferenceBody(string? Kind, bool? Enabled);

public static class NotificationEndpoints
{
    public static void MapNotifications(this RouteGroupBuilder api)
    {
        api.MapGet("/notifications", List).RequireUser();
        api.MapPost("/notifications/read", Read).RequireUser();
        api.MapGet("/notifications/preferences", Preferences).RequireUser();
        api.MapPut("/notifications/preferences", SetPreference).RequireUser();
    }

    static async Task<IResult> List(ProjectContext project, NotificationRepository notifications, int? limit, CancellationToken ct) =>
        ApiResults.Ok(await notifications.ListAsync(project.ProjectId, project.UserId!.Value, Math.Clamp(limit ?? 30, 1, 100), ct),
            AppJsonContext.Default.NotificationsResponse);

    static async Task<IResult> Read(ProjectContext project, NotificationRepository notifications, CancellationToken ct)
    {
        await notifications.MarkReadAsync(project.ProjectId, project.UserId!.Value, ct);
        return Results.NoContent();
    }

    static async Task<IResult> Preferences(ProjectContext project, NotificationRepository notifications, CancellationToken ct) =>
        ApiResults.Ok(await notifications.PreferencesAsync(project.ProjectId, project.UserId!.Value, ct),
            AppJsonContext.Default.NotificationPreferencesResponse);

    static async Task<IResult> SetPreference(NotificationPreferenceBody req, ProjectContext project, NotificationRepository notifications, CancellationToken ct)
    {
        await notifications.SetPreferenceAsync(project.ProjectId, project.UserId!.Value, Ensure.NotBlank(req.Kind, "kind"),
            req.Enabled ?? throw new ValidationException(NotificationErrors.EnabledRequired), ct);
        return Results.NoContent();
    }
}
