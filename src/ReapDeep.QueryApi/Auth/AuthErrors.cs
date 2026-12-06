using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Auth;

public static class AuthErrors
{
    public static readonly ApiError ValidEmailRequired = new("auth.valid_email_required", "A valid email is required");

    public static readonly ApiError CurrentPasswordRequired = new("auth.current_password_required", "current_password is required");

    public static readonly ApiError NotSignedIn = new("auth.not_signed_in", "Not signed in");

    public static readonly ApiError EmailPasswordRequired = new("auth.email_password_required", "email and password are required");

    public static readonly ApiError InvalidEmailPassword = new("auth.invalid_email_password", "Invalid email or password");

    public static readonly ApiError CurrentPasswordIncorrect = new("auth.current_password_incorrect", "Current password is incorrect");

    public static readonly ApiError SsoRequired = new("auth.sso_required", "Sign in with SSO for your organization");

    public static readonly ApiError SsoSessionNotAllowed = new("auth.sso_session_not_allowed", "This action is not available in an SSO session");

    public static readonly ApiError PasswordResetEmailAvailableSmtpServer = new("auth.password_reset_email_available_smtp_server", "Password reset by email is not available: no SMTP server is configured");

    public static readonly ApiError CatalogWriteKeyUsedCatalogEndpoints = new("auth.catalog_write_key_used_catalog_endpoints", "A catalog_write key can only be used for the catalog endpoints");

    public static readonly ApiError ServerKeyWorksIngestionApiRecommender = new("auth.server_key_works_ingestion_api_recommender", "A server key works with the Ingestion API and the Recommender, not with the Query API");

    public static readonly ApiError InvalidMissingApiKey = new("auth.invalid_missing_api_key", "Invalid or missing API key");

    public static ApiError ProjectHeaderRequired(object? projectHeader) =>
        new("auth.project_header_required", $"{projectHeader} header is required");

    public static readonly ApiError NoProjectAccess = new("auth.no_project_access", "You do not have access to this project");

    public static readonly ApiError ActionRequiresSignedUser = new("auth.action_requires_signed_user", "This action requires a signed-in user");

    public static readonly ApiError ActionRequiresOwnerAdminRoleCatalog = new("auth.action_requires_owner_admin_role_catalog", "This action requires the owner or admin role, or a catalog_write API key");

    public static readonly ApiError ActionRequiresOwnerRole = new("auth.action_requires_owner_role", "This action requires the owner role");

    public static readonly ApiError ActionRequiresOwnerAdminRole = new("auth.action_requires_owner_admin_role", "This action requires the owner or admin role");

    public static readonly ApiError ActionRequiresEditorRole = new("auth.action_requires_editor_role", "This action requires the editor, admin or owner role");

    public static readonly ApiError InvalidLink = new("auth.invalid_link", "This link is invalid, already used or expired");

    public static readonly ApiError AccountEmailConfirmationMismatch = new("auth.account_email_confirmation_mismatch", "confirm_email must match your account email");

    public static readonly ApiError AccountPasswordIncorrect = new("auth.account_password_incorrect", "Password is incorrect");

    public static ApiError AccountLastOwner(string organizations) =>
        new("account.last_owner", $"You are the last owner of: {organizations}; transfer ownership first");

    public static ApiError AccountSoleMemberOrganizations(string organizations) =>
        new("account.sole_member_organizations", $"You are the only member of: {organizations}; delete these organizations to continue");

    public static readonly ApiError PasswordLength = new("auth.password_length", "Password must be 8-1024 characters", "password");

    public static readonly ApiError ProjectQuotaExceeded = new("quota.project_exceeded", "This project is over its request quota for this minute");

    public static readonly ApiError TooManyRequests = new("quota.too_many_requests", "Too many requests; slow down and retry after the time in Retry-After");
}
