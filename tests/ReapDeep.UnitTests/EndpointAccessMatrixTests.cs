using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ReapDeep.QueryApi;
using ReapDeep.QueryApi.Auth;

namespace ReapDeep.UnitTests;

public class EndpointAccessMatrixTests
{
    enum Expected
    {
        Project,
        AnyUser,
        Editor,
        Manager,
        Owner,
        CatalogRead,
        CatalogWrite,
        Auth,
        Platform,
    }

    const string Matrix = """
GET /api/v1/actions Project
POST /api/v1/actions Editor
PUT /api/v1/actions/{id:long} Editor
DELETE /api/v1/actions/{id:long} Editor
GET /api/v1/ai/notes AnyUser
GET /api/v1/ai/schedule AnyUser
PUT /api/v1/ai/schedule Manager
POST /api/v1/experiments/{id:long}/explain Editor
POST /api/v1/ai/explain Editor
POST /api/v1/ai/query Editor
POST /api/v1/ai/dashboard Editor
POST /api/v1/ai/cohort Editor
POST /api/v1/ai/experiment-design Editor
POST /api/v1/ai/digest Editor
POST /api/v1/ai/schema-suggestions Editor
GET /api/v1/organization/ai AnyUser
PUT /api/v1/organization/ai Manager
GET /api/v1/organization/ai/usage AnyUser
GET /api/v1/alerts AnyUser
POST /api/v1/alerts Manager
PUT /api/v1/alerts/{id:long} Manager
DELETE /api/v1/alerts/{id:long} Manager
POST /api/v1/alerts/{id:long}/check Manager
GET /api/v1/alerts/{id:long}/events AnyUser
GET /api/v1/alerts/{id:long}/events/{eventId:long}/root-cause AnyUser
POST /api/v1/alerts/{id:long}/events/{eventId:long}/root-cause/explain Editor
POST /api/v1/alerts/{id:long}/events/{eventId:long}/retry Manager
POST /api/v1/alerts/test Manager
POST /api/v1/query/trends Project
POST /api/v1/query/funnels Project
POST /api/v1/query/funnels/persons Project
POST /api/v1/query/retention Project
POST /api/v1/query/paths Project
POST /api/v1/query/rfm Project
POST /api/v1/query/rfm/migration Project
GET /api/v1/persons/{personId}/rfm Project
POST /api/v1/query/lifecycle Project
POST /api/v1/query/stickiness Project
POST /api/v1/query/funnels/correlation Project
POST /api/v1/query/funnels/correlation/property Project
POST /api/v1/query/web Project
POST /api/v1/query/heatmap Project
GET /api/v1/events Project
GET /api/v1/annotations Project
POST /api/v1/annotations Editor
DELETE /api/v1/annotations/{id:long} Editor
GET /api/v1/api-keys Manager
POST /api/v1/api-keys Manager
DELETE /api/v1/api-keys/{id:long} Manager
GET /api/v1/items CatalogRead
GET /api/v1/items/{itemId} CatalogRead
PUT /api/v1/items CatalogWrite
DELETE /api/v1/items/{itemId} CatalogWrite
GET /api/v1/recommendations/models Project
POST /api/v1/recommendations/evaluate AnyUser
GET /api/v1/recommendations/performance Project
GET /api/v1/cohorts Project
GET /api/v1/cohorts/{id:long} Project
GET /api/v1/cohorts/{id:long}/persons Project
GET /api/v1/cohorts/{id:long}/usage Project
GET /api/v1/persons/{personId}/cohorts Project
POST /api/v1/cohorts Editor
POST /api/v1/cohorts/preview AnyUser
PUT /api/v1/cohorts/{id:long} Editor
PUT /api/v1/cohorts/{id:long}/members Editor
POST /api/v1/cohorts/{id:long}/recalculate Editor
DELETE /api/v1/cohorts/{id:long} Editor
GET /api/v1/project/currency Project
PUT /api/v1/project/currency Manager
GET /api/v1/dashboards Project
GET /api/v1/dashboards/{id:long} Project
POST /api/v1/dashboards Editor
POST /api/v1/dashboards/from-draft Editor
PUT /api/v1/dashboards/{id:long} Editor
DELETE /api/v1/dashboards/{id:long} Editor
GET /api/v1/deletion-requests AnyUser
POST /api/v1/deletion-requests Manager
GET /api/v1/destinations AnyUser
POST /api/v1/destinations Manager
GET /api/v1/destinations/{id:long} AnyUser
PATCH /api/v1/destinations/{id:long} Manager
DELETE /api/v1/destinations/{id:long} Manager
POST /api/v1/destinations/{id:long}/pause Manager
POST /api/v1/destinations/{id:long}/resume Manager
POST /api/v1/destinations/{id:long}/test Manager
POST /api/v1/destinations/{id:long}/rotate-secret Manager
GET /api/v1/destinations/{id:long}/exports AnyUser
POST /api/v1/destinations/{id:long}/exports/{day} Manager
GET /api/v1/experiments Project
GET /api/v1/experiments/{id:long} Project
GET /api/v1/experiments/{id:long}/results Project
POST /api/v1/experiments/sample-size AnyUser
POST /api/v1/experiments Manager
PUT /api/v1/experiments/{id:long} Manager
POST /api/v1/experiments/{id:long}/start Manager
POST /api/v1/experiments/{id:long}/stop Manager
DELETE /api/v1/experiments/{id:long} Manager
GET /api/v1/flags Project
GET /api/v1/flags/{id:long} Project
POST /api/v1/flags Manager
PUT /api/v1/flags/{id:long} Manager
DELETE /api/v1/flags/{id:long} Manager
GET /api/v1/groups Project
GET /api/v1/groups/detail Project
DELETE /api/v1/groups Manager
GET /api/v1/group-types Project
DELETE /api/v1/group-types/{name} Manager
POST /api/v1/group-types/{name}/restore Manager
GET /api/v1/insights Project
POST /api/v1/insights Editor
PUT /api/v1/insights/{id:long} Editor
DELETE /api/v1/insights/{id:long} Editor
GET /api/v1/data-quality/schema Project
GET /api/v1/data-quality/sensitive Project
DELETE /api/v1/data-quality/sensitive/{id:long} Editor
PUT /api/v1/definitions/events/{name}/description Editor
PUT /api/v1/definitions/properties/{scope}/{name}/description Editor
GET /api/v1/members AnyUser
POST /api/v1/members Manager
PATCH /api/v1/members/{userId:long} Manager
POST /api/v1/members/{userId:long}/invite Manager
POST /api/v1/members/{userId:long}/link Manager
DELETE /api/v1/members/{userId:long} AnyUser
GET /api/v1/metadata Project
GET /api/v1/notifications AnyUser
POST /api/v1/notifications/read AnyUser
GET /api/v1/notifications/preferences AnyUser
PUT /api/v1/notifications/preferences AnyUser
GET /api/v1/persons Project
GET /api/v1/persons/{personId} Project
GET /api/v1/project Project
PATCH /api/v1/project Manager
GET /api/v1/project/autocapture Project
PUT /api/v1/project/autocapture Manager
GET /api/v1/project/replay Project
PUT /api/v1/project/replay Manager
POST /api/v1/projects Owner
PUT /api/v1/project/retention Owner
DELETE /api/v1/project Owner
POST /api/v1/project/recommendation-secret Manager
GET /api/v1/sso Owner
PUT /api/v1/sso/oidc Owner
DELETE /api/v1/sso/oidc Owner
PUT /api/v1/sso/saml Owner
DELETE /api/v1/sso/saml Owner
PUT /api/v1/sso/domains Owner
PUT /api/v1/sso/enforcement Owner
GET /api/v1/sso/scim-tokens Owner
POST /api/v1/sso/scim-tokens Owner
DELETE /api/v1/sso/scim-tokens/{id:long} Owner
GET /api/v1/recordings Project
GET /api/v1/recordings/{sessionId} Project
GET /api/v1/recordings/{sessionId}/chunks/{seq:int} Project
GET /api/v1/recordings/{sessionId}/chunks Project
GET /api/v1/recordings/{sessionId}/events Project
DELETE /api/v1/recordings/{sessionId} Manager
POST /api/v1/auth/login Auth
POST /api/v1/auth/logout Auth
GET /api/v1/auth/me Auth
POST /api/v1/auth/password Auth
POST /api/v1/auth/password/forgot Auth
POST /api/v1/auth/token Auth
POST /api/v1/auth/password/reset Auth
POST /api/v1/auth/account/delete Auth
POST /api/v1/auth/sso/start Auth
GET /api/v1/auth/sso/oidc/callback Auth
GET /api/v1/auth/sso/saml/metadata Auth
POST /api/v1/auth/sso/saml/acs Auth
GET /api/v1/auth/sso/saml/complete Auth
GET /api/v1/platform/organizations Platform
PUT /api/v1/platform/organizations/{id:long}/ai Platform
GET /api/v1/platform/audit Platform
""";

    [Fact]
    public void Project_auth_and_platform_endpoints_match_the_expected_matrix()
    {
        var expected = Matrix.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(parts => $"{parts[0]} {parts[1]}", parts => Enum.Parse<Expected>(parts[2]));

        var app = WebApplication.CreateSlimBuilder().Build();
        app.MapQueryApi();

        var actual = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/api/v1", StringComparison.Ordinal) == true)
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Select(method =>
                new KeyValuePair<string, Expected>(
                    $"{method} {endpoint.RoutePattern.RawText}",
                    ExpectedOf(endpoint.RoutePattern.RawText!, endpoint.Metadata.GetOrderedMetadata<EndpointAccessMetadata>().LastOrDefault()?.Access))))
            .ToDictionary(pair => pair.Key, pair => pair.Value);

        Assert.Equal(expected.Count, actual.Count);
        Assert.Equal(expected.OrderBy(pair => pair.Key).ToList(), actual.OrderBy(pair => pair.Key).ToList());
    }

    [Fact]
    public void Only_control_plane_endpoints_are_allowed_in_any_region()
    {
        var app = WebApplication.CreateSlimBuilder().Build();
        app.MapQueryApi();

        var anyRegion = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<AnyRegionMetadata>() is not null)
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Select(method =>
                $"{method} {endpoint.RoutePattern.RawText}"))
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(["DELETE /api/v1/project", "GET /api/v1/members", "GET /api/v1/project", "POST /api/v1/projects"], anyRegion);
    }

    static Expected ExpectedOf(string path, EndpointAccess? access) =>
        path.StartsWith("/api/v1/auth", StringComparison.Ordinal) ? Expected.Auth
        : path.StartsWith("/api/v1/platform", StringComparison.Ordinal) ? Expected.Platform
        : access switch
        {
            null or EndpointAccess.Project => Expected.Project,
            EndpointAccess.AnyUser => Expected.AnyUser,
            EndpointAccess.Editor => Expected.Editor,
            EndpointAccess.Manager => Expected.Manager,
            EndpointAccess.Owner => Expected.Owner,
            EndpointAccess.CatalogRead => Expected.CatalogRead,
            EndpointAccess.CatalogWrite => Expected.CatalogWrite,
            _ => throw new InvalidOperationException(path),
        };
}
