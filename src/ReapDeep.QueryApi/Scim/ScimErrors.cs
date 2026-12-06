using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Scim;

public static class ScimErrors
{
    public static readonly ApiError Unauthorized = new("scim.unauthorized", "A valid SCIM bearer token is required");

    public static readonly ApiError InvalidSyntax = new("scim.invalid_syntax", "The request body is not valid SCIM");

    public static readonly ApiError UnsupportedContentType = new("scim.unsupported_content_type", "The request body must be application/scim+json or application/json");

    public static readonly ApiError BodyTooLarge = new("scim.body_too_large", "The request body may be at most 64 KB");

    public static readonly ApiError InvalidFilter = new("scim.invalid_filter", "Only userName eq and externalId eq filters are supported");

    public static readonly ApiError InvalidValue = new("scim.invalid_value", "The request contains an invalid value");

    public static readonly ApiError InvalidEmail = new("scim.invalid_email", "userName must be an email address of at most 254 characters");

    public static readonly ApiError DomainNotAllowed = new("scim.domain_not_allowed", "The email domain is not one of the organization's SSO domains");

    public static readonly ApiError Mutability = new("scim.mutability", "userName cannot be changed by SCIM");

    public static readonly ApiError Uniqueness = new("scim.uniqueness", "The user is already provisioned or is already a member");

    public static readonly ApiError ProtectedUser = new("scim.protected_user", "Owners and admins are managed in the dashboard");

    public static readonly ApiError UserNotFound = new("scim.user_not_found", "User not found");

    public static readonly ApiError NoTarget = new("scim.no_target", "The attribute cannot be removed");

    public static readonly ApiError TokenNotFound = new("scim.token_not_found", "SCIM token not found");

    public static readonly ApiError TokenLimitReached = new("scim.token_limit_reached", "The active SCIM token limit for this organization has been reached");

    public static readonly ApiError TooManyRequests = new("scim.too_many_requests", "Too many SCIM requests; try again later");
}
