using System.Text.Json.Serialization;
using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Scim;

public sealed record ScimTokenRow(long Id, string Name, string Prefix, DateTime CreatedAt, DateTime? LastUsedAt, DateTime? RevokedAt);

public sealed record ScimTokensResponse(List<ScimTokenRow> Tokens);

public sealed record CreateScimTokenRequest(string? Name);

public sealed record CreatedScimToken(ScimTokenRow Token, string Secret);

public sealed record ScimName(string? Formatted, string? GivenName = null, string? FamilyName = null);

public sealed record ScimEmail(string Value, string Type = "work", bool Primary = true);

public sealed record ScimMeta(string ResourceType, DateTime Created, DateTime LastModified, string Location);

public sealed record ScimUserResource(List<string> Schemas, string Id, string? ExternalId, string UserName, ScimName Name, string DisplayName,
    List<ScimEmail> Emails, bool Active, ScimMeta Meta)
{
    public static ScimUserResource Create(string id, string? externalId, string userName, string displayName, bool active, DateTime created,
        DateTime lastModified, string location) =>
        new([ScimSchemas.User], id, externalId, userName, new ScimName(displayName), displayName,
            [new ScimEmail(userName, "work", true)], active, new ScimMeta("User", created, lastModified, location));
}

public sealed record ScimUsersResponse(List<string> Schemas, int TotalResults, int StartIndex, int ItemsPerPage,
    [property: JsonPropertyName("Resources")] List<ScimUserResource> Resources)
{
    public static ScimUsersResponse Create(int totalResults, int startIndex, int itemsPerPage, List<ScimUserResource> resources) =>
        new([ScimSchemas.ListResponse], totalResults, startIndex, itemsPerPage, resources);
}

public sealed record ScimErrorBody(List<string> Schemas, string Status, string? ScimType, string Detail)
{
    public static ScimErrorBody Create(int status, ApiError error, string? scimType = null) =>
        new([ScimSchemas.Error], status.ToString(System.Globalization.CultureInfo.InvariantCulture), scimType, error.Message);
}

public sealed record ScimSupported(bool Supported);

public sealed record ScimBulk(bool Supported, int MaxOperations, int MaxPayloadSize);

public sealed record ScimFilterSupport(bool Supported, int MaxResults);

public sealed record ScimAuthenticationScheme(string Type, string Name, string Description, bool Primary);

public sealed record ScimServiceProviderConfig(List<string> Schemas, ScimSupported Patch, ScimBulk Bulk, ScimFilterSupport Filter,
    ScimSupported ChangePassword, ScimSupported Sort, ScimSupported Etag, List<ScimAuthenticationScheme> AuthenticationSchemes)
{
    public static ScimServiceProviderConfig Create(int maxResults) =>
        new([ScimSchemas.ServiceProviderConfig], new ScimSupported(true), new ScimBulk(false, 0, 0), new ScimFilterSupport(true, maxResults),
            new ScimSupported(false), new ScimSupported(false), new ScimSupported(false),
            [new ScimAuthenticationScheme("oauthbearertoken", "OAuth Bearer Token", "Authentication scheme using the OAuth Bearer Token Standard", true)]);
}

public sealed record ScimResourceType(List<string> Schemas, string Id, string Name, string Endpoint, string Description, string Schema);

public sealed record ScimResourceTypesResponse(List<string> Schemas, int TotalResults,
    [property: JsonPropertyName("Resources")] List<ScimResourceType> Resources)
{
    public static ScimResourceTypesResponse Create() =>
        new([ScimSchemas.ListResponse], 1,
            [new ScimResourceType([ScimSchemas.ResourceType], "User", "User", "/Users", "Organization member", ScimSchemas.User)]);
}

public sealed record ScimSchemaAttribute(string Name, string Type, bool MultiValued = false, bool Required = false, string? Mutability = null,
    string? Returned = null, string? Uniqueness = null, string? Description = null, List<ScimSchemaAttribute>? SubAttributes = null);

public sealed record ScimSchema(List<string> Schemas, string Id, string Name, string Description, List<ScimSchemaAttribute> Attributes);

public sealed record ScimSchemasResponse(List<string> Schemas, int TotalResults,
    [property: JsonPropertyName("Resources")] List<ScimSchema> Resources)
{
    public static ScimSchemasResponse Create() =>
        new([ScimSchemas.ListResponse], 1,
        [
            new ScimSchema([ScimSchemas.Schema], ScimSchemas.User, "User", "Organization member",
            [
                new("userName", "string", Required: true, Mutability: "readOnly", Uniqueness: "server", Description: "The member's email address"),
                new("externalId", "string", Mutability: "readWrite", Description: "The provisioning client's identifier"),
                new("name", "complex", Mutability: "readWrite", Description: "The member's name",
                    SubAttributes:
                    [
                        new("formatted", "string", Mutability: "readWrite"),
                        new("givenName", "string", Mutability: "readWrite"),
                        new("familyName", "string", Mutability: "readWrite"),
                    ]),
                new("displayName", "string", Mutability: "readWrite", Description: "The member's display name"),
                new("emails", "complex", MultiValued: true, Mutability: "readWrite", Description: "Email addresses",
                    SubAttributes:
                    [
                        new("value", "string"),
                        new("type", "string"),
                        new("primary", "boolean"),
                    ]),
                new("active", "boolean", Mutability: "readWrite", Description: "Whether the member can access the organization"),
            ])
        ]);
}

public static class ScimSchemas
{
    public const string User = "urn:ietf:params:scim:schemas:core:2.0:User";
    public const string ListResponse = "urn:ietf:params:scim:api:messages:2.0:ListResponse";
    public const string Error = "urn:ietf:params:scim:api:messages:2.0:Error";
    public const string PatchOp = "urn:ietf:params:scim:api:messages:2.0:PatchOp";
    public const string ServiceProviderConfig = "urn:ietf:params:scim:schemas:core:2.0:ServiceProviderConfig";
    public const string ResourceType = "urn:ietf:params:scim:schemas:core:2.0:ResourceType";
    public const string Schema = "urn:ietf:params:scim:schemas:core:2.0:Schema";
}
