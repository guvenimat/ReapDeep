namespace ReapDeep.QueryApi.Sso;

public sealed record SsoOidcConfig(bool Enabled, string? Issuer, string? ClientId, bool HasClientSecret, string DefaultRole, string CallbackUrl);
public sealed record SsoSamlConfig(bool Enabled, string? IdpEntityId, string? IdpSsoUrl, string? CertificateSubject, DateTimeOffset? CertificateNotAfter,
    string DefaultRole, string SpEntityId, string AcsUrl, string MetadataUrl);
public sealed record SsoSamlServiceProvider(string EntityId, string AcsUrl, string MetadataUrl);
public sealed record SsoResponse(SsoOidcConfig? Oidc, SsoSamlConfig? Saml, SsoSamlServiceProvider SamlServiceProvider, List<string> Domains, bool Enforced,
    string ScimBaseUrl);
public sealed record SsoOidcBody(string? Issuer, string? ClientId, string? ClientSecret, string? DefaultRole, bool? Enabled);
public sealed record SsoSamlBody(string? IdpEntityId, string? IdpSsoUrl, string? IdpCertificate, string? DefaultRole, bool? Enabled);
public sealed record SsoDomainsBody(List<string>? Domains);
public sealed record SsoEnforcementBody(bool? Enforced);
public sealed record SsoStartRequest(string? Email, string? ReturnTo);
public sealed record SsoStartResponse(string RedirectUrl);

public sealed record SsoTransaction(long OrganizationId, string Issuer, string ClientId, string Nonce, string Verifier, string BindingHash, string ReturnTo,
    string EmailHint);

public sealed record SamlTransaction(long OrganizationId, string IdpEntityId, string RequestId, string BindingHash, string ReturnTo, string EmailHint);
public sealed record SamlCompletion(long OrganizationId, long UserId, string BindingHash, string ReturnTo);
