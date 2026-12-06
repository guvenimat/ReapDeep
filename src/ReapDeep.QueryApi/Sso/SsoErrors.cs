using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Sso;

public sealed class SsoConflictException(ApiError error) : ApiException(error);

public static class SsoErrors
{
    public static readonly ApiError NotConfigured = new("sso.not_configured", "SSO is not configured");

    public static readonly ApiError Unavailable = new("sso.unavailable", "SSO sign-in is not available right now");

    public static readonly ApiError DiscoveryFailed = new("sso.discovery_failed", "The identity provider's discovery document could not be loaded or is invalid");

    public static readonly ApiError DomainTaken = new("sso.domain_taken", "This domain belongs to another organization");

    public static readonly ApiError EnforcementRequiresSso = new("sso.enforcement_requires_sso", "Turn on OIDC or SAML with at least one domain before enforcing SSO");

    public static readonly ApiError OtherProtocolEnabled = new("sso.other_protocol_enabled", "The other SSO protocol is already enabled; disable it before enabling this one");

    public static readonly ApiError InvalidIdpEntityId = new("sso.invalid_idp_entity_id", "idp_entity_id must be 1-1024 characters", "idp_entity_id");

    public static readonly ApiError InvalidIdpSsoUrl = new("sso.invalid_idp_sso_url", "idp_sso_url must be an absolute http or https URL without a fragment", "idp_sso_url");

    public static readonly ApiError InvalidCertificate = new("sso.invalid_certificate", "idp_certificate must be a PEM or base64 DER X.509 certificate", "idp_certificate");

    public static readonly ApiError ExpiredCertificate = new("sso.expired_certificate", "idp_certificate is expired", "idp_certificate");

    public static readonly ApiError WeakCertificateKey = new("sso.weak_certificate_key", "idp_certificate must contain an RSA public key of at least 2048 bits", "idp_certificate");

    public static readonly ApiError NotConfiguredForDomain = new("sso.not_configured_for_domain", "No SSO configuration was found for this email domain");

    public static readonly ApiError InvalidIssuer = new("sso.invalid_issuer", "issuer must be an absolute http or https URL without a query or fragment", "issuer");

    public static readonly ApiError InvalidClientId = new("sso.invalid_client_id", "client_id must be 1-255 characters", "client_id");

    public static readonly ApiError InvalidClientSecret = new("sso.invalid_client_secret", "client_secret must be 1-1024 characters", "client_secret");

    public static readonly ApiError ClientSecretRequired = new("sso.client_secret_required", "client_secret is required when no secret is stored", "client_secret");

    public static readonly ApiError InvalidDefaultRole = new("sso.invalid_default_role", "default_role must be editor or viewer", "default_role");

    public static readonly ApiError EnabledRequired = new("sso.enabled_required", "enabled is required", "enabled");

    public static readonly ApiError EnforcedRequired = new("sso.enforced_required", "enforced is required", "enforced");

    public static readonly ApiError TooManyDomains = new("sso.too_many_domains", "At most 20 domains can be configured");

    public static readonly ApiError DomainsRequired = new("sso.domains_required", "domains is required", "domains");

    public static readonly ApiError InvalidDomain = new("sso.invalid_domain", "Each domain must be a hostname with at least one dot");

    public static readonly ApiError InvalidEmail = new("sso.invalid_email", "A valid email is required");

    public static readonly ApiError SecretUnreadable = new("sso.secret_unreadable", "The stored client secret cannot be read");
}
