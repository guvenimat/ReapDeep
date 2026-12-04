using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Infrastructure;

public static class ApiErrors
{
    public static readonly ApiError ExplainDisabledEnvironment = new("api.explain_disabled_environment", "explain is disabled in this environment");

    public static readonly ApiError ResourceLimit = new("analytics.resource_limit", "Query exceeded the database resource limits; narrow the date range or filters");

    public static readonly ApiError DatabaseBusy = new("analytics.busy", "The analytics database is busy; try again in a few seconds");

    public static readonly ApiError DatabaseUnavailable = new("analytics.unavailable", "The analytics database is not reachable right now");

    public static readonly ApiError QueryFailed = new("analytics.query_failed", "Query failed in the analytics database");
}
