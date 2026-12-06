using ReapDeep.QueryApi.Actions;
using ReapDeep.QueryApi.Ai;
using ReapDeep.QueryApi.Alerts;
using ReapDeep.QueryApi.Annotations;
using ReapDeep.QueryApi.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Catalog;
using ReapDeep.QueryApi.Cohorts;
using ReapDeep.QueryApi.Currency;
using ReapDeep.QueryApi.DataQuality;
using ReapDeep.QueryApi.Deletion;
using ReapDeep.QueryApi.Destinations;
using ReapDeep.QueryApi.Experiments;
using ReapDeep.QueryApi.Flags;
using ReapDeep.QueryApi.Groups;
using ReapDeep.QueryApi.Health;
using ReapDeep.QueryApi.Insights;
using ReapDeep.QueryApi.Metadata;
using ReapDeep.QueryApi.Organization;
using ReapDeep.QueryApi.Persons;
using ReapDeep.QueryApi.Replay;
using ReapDeep.QueryApi.Scim;
using ReapDeep.QueryApi.Sso;

namespace ReapDeep.QueryApi;

public static class ApiRoutes
{
    public static void MapQueryApi(this WebApplication app)
    {
        app.MapHealth();
        app.MapGroup("/api/v1/auth").MapAuth();

        var api = app.MapGroup("/api/v1").RequireProjectAccess();
        api.MapAnalytics();
        api.MapPersons();
        api.MapGroups();
        api.MapMetadata();
        api.MapDataQuality();
        api.MapInsights();
        api.MapAnnotations();
        api.MapActions();
        api.MapAi();
        api.MapAiAccess();
        ReapDeep.QueryApi.Notifications.NotificationEndpoints.MapNotifications(api);
        app.MapPlatform();
        api.MapDashboards();
        api.MapMembers();
        api.MapApiKeys();
        api.MapProjects();
        api.MapCurrency();
        api.MapDeletionRequests();
        api.MapCohorts();
        api.MapCatalog();
        api.MapAlerts();
        api.MapFlags();
        api.MapExperiments();
        api.MapReplay();
        api.MapDestinations();
        api.MapSso();
        api.MapScimTokens();
        app.MapScim();
    }
}
