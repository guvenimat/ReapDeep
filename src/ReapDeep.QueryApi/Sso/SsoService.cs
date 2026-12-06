using ReapDeep.Analytics;
using ReapDeep.Destinations;
using ReapDeep.QueryApi.Auth;

namespace ReapDeep.QueryApi.Sso;

public sealed class SsoService(SsoRepository repository, OidcClient oidc, SsoOptions options, AuthOptions auth, ILogger<SsoService> log)
{
    readonly SecretBox? _secretBox = string.IsNullOrWhiteSpace(options.EncryptionKey) ? null : new SecretBox(options.EncryptionKey);

    public bool Configured => _secretBox is not null;

    public string CallbackUrl => auth.PublicBaseUrl + "/api/v1/auth/sso/oidc/callback";

    public string SamlSpEntityId => auth.PublicBaseUrl + "/api/v1/auth/sso/saml/metadata";

    public string SamlAcsUrl => auth.PublicBaseUrl + "/api/v1/auth/sso/saml/acs";

    public async Task<SsoResponse> GetAsync(long projectId, CancellationToken ct)
    {
        var oidcRow = await repository.GetOidcAsync(projectId, ct);
        var samlRow = await repository.GetSamlAsync(projectId, ct);
        var domains = await repository.ListDomainsAsync(projectId, ct);
        var enforced = await repository.IsEnforcedAsync(projectId, ct);
        var oidc = oidcRow is null
            ? null
            : new SsoOidcConfig(oidcRow.Enabled, oidcRow.Issuer, oidcRow.ClientId, !string.IsNullOrWhiteSpace(oidcRow.ClientSecretEncrypted),
                oidcRow.DefaultRole, CallbackUrl);
        var saml = samlRow is null ? null : SamlConfig(samlRow);
        return new SsoResponse(oidc, saml, new SsoSamlServiceProvider(SamlSpEntityId, SamlAcsUrl, SamlSpEntityId), domains, enforced,
            auth.PublicBaseUrl + "/scim/v2");
    }

    public async Task<SsoResponse> SaveOidcAsync(long projectId, SsoOidcBody body, CancellationToken ct)
    {
        var issuer = SsoRules.NormalizeIssuer(body.Issuer, options.AllowHttpIssuers);
        var clientId = body.ClientId?.Trim();
        Ensure.That(clientId is { Length: >= 1 and <= 255 }, SsoErrors.InvalidClientId);
        var defaultRole = body.DefaultRole;
        Ensure.That(defaultRole is Roles.Editor or Roles.Viewer, SsoErrors.InvalidDefaultRole);
        Ensure.That(body.Enabled is not null, SsoErrors.EnabledRequired);
        var enabled = body.Enabled!.Value;

        var existing = await repository.GetOidcAsync(projectId, ct);
        string secretEncrypted;
        if (body.ClientSecret is not null)
        {
            Ensure.That(body.ClientSecret.Length is >= 1 and <= 1024, SsoErrors.InvalidClientSecret);
            secretEncrypted = _secretBox!.Encrypt(body.ClientSecret);
        }
        else
        {
            Ensure.That(!string.IsNullOrWhiteSpace(existing?.ClientSecretEncrypted), SsoErrors.ClientSecretRequired);
            secretEncrypted = existing!.ClientSecretEncrypted!;
        }

        if (enabled)
        {
            if (SsoRules.BlocksProtocolSwitch(enabled, await repository.IsOtherProtocolEnabledAsync(projectId, "oidc", ct)))
                throw new SsoConflictException(SsoErrors.OtherProtocolEnabled);
            try
            {
                await oidc.GetDiscoveryAsync(issuer, refresh: true, ct);
            }
            catch (Exception ex) when (ex is SsoDiscoveryException or SsoHttpException)
            {
                log.LogInformation("SSO discovery failed for issuer {Issuer}", issuer);
                throw new ValidationException(SsoErrors.DiscoveryFailed);
            }
        }

        if (await repository.UpsertOidcAsync(projectId, issuer, clientId!, secretEncrypted, defaultRole!, enabled, ct))
            throw new SsoConflictException(SsoErrors.OtherProtocolEnabled);
        return await GetAsync(projectId, ct);
    }

    public async Task<SsoResponse> SaveSamlAsync(long projectId, SsoSamlBody body, CancellationToken ct)
    {
        var idpEntityId = SamlRules.NormalizeEntityId(body.IdpEntityId);
        var idpSsoUrl = SamlRules.NormalizeSsoUrl(body.IdpSsoUrl, options.AllowHttpIssuers);
        var certificate = SamlRules.NormalizeCertificate(body.IdpCertificate);
        var defaultRole = body.DefaultRole;
        Ensure.That(defaultRole is Roles.Editor or Roles.Viewer, SsoErrors.InvalidDefaultRole);
        Ensure.That(body.Enabled is not null, SsoErrors.EnabledRequired);
        var enabled = body.Enabled!.Value;
        if (SsoRules.BlocksProtocolSwitch(enabled, await repository.IsOtherProtocolEnabledAsync(projectId, "saml", ct)))
            throw new SsoConflictException(SsoErrors.OtherProtocolEnabled);

        if (await repository.UpsertSamlAsync(projectId, idpEntityId, idpSsoUrl, certificate, defaultRole!, enabled, ct))
            throw new SsoConflictException(SsoErrors.OtherProtocolEnabled);
        return await GetAsync(projectId, ct);
    }

    public Task DeleteOidcAsync(long projectId, CancellationToken ct) => repository.DeleteOidcAsync(projectId, ct);

    public Task DeleteSamlAsync(long projectId, CancellationToken ct) => repository.DeleteSamlAsync(projectId, ct);

    public async Task<(SsoResponse? State, string? Taken)> ReplaceDomainsAsync(long projectId, SsoDomainsBody body, CancellationToken ct)
    {
        Ensure.That(body.Domains is not null, SsoErrors.DomainsRequired);
        var domains = SsoRules.NormalizeDomains(body.Domains);
        var taken = await repository.ReplaceDomainsAsync(projectId, domains, ct);
        return taken is null ? (await GetAsync(projectId, ct), null) : (null, taken);
    }

    public async Task<(SsoResponse State, List<long> UserIds)> SetEnforcementAsync(long projectId, bool enforced, CancellationToken ct)
    {
        if (enforced) Ensure.That(await repository.HasEnabledConfigWithDomainAsync(projectId, ct), SsoErrors.EnforcementRequiresSso);
        var userIds = await repository.SetEnforcementAsync(projectId, enforced, ct);
        return (await GetAsync(projectId, ct), userIds);
    }

    public Task<SsoRepository.SsoOrganizationRecord?> FindByDomainAsync(string domain, CancellationToken ct) =>
        repository.FindOrganizationByDomainAsync(domain, ct);

    public Task<SsoRepository.SsoConfigRecord?> GetConfigAsync(long organizationId, CancellationToken ct) =>
        repository.GetOidcByOrganizationAsync(organizationId, ct);

    public Task<SsoRepository.SsoConfigRecord?> GetSamlConfigAsync(long organizationId, CancellationToken ct) =>
        repository.GetSamlByOrganizationAsync(organizationId, ct);

    public Task<bool> IsDomainAllowedAsync(long organizationId, string domain, CancellationToken ct) =>
        repository.IsDomainAllowedAsync(organizationId, domain, ct);

    public Task<SsoProvisionResult> ProvisionAsync(long organizationId, string protocol, string issuer, string subject, string email, string name,
        CancellationToken ct) =>
        repository.ProvisionAsync(organizationId, protocol, issuer, subject, email, name, ct);

    SsoSamlConfig SamlConfig(SsoRepository.SsoConfigRecord row)
    {
        var (subject, notAfter) = SamlRules.DescribeCertificate(row.IdpCertificate);
        return new SsoSamlConfig(row.Enabled, row.Issuer, row.IdpSsoUrl, subject, notAfter, row.DefaultRole, SamlSpEntityId, SamlAcsUrl,
            SamlSpEntityId);
    }

    public string? DecryptSecret(string? ciphertext)
    {
        if (_secretBox is null || string.IsNullOrWhiteSpace(ciphertext)) return null;
        try
        {
            return _secretBox.Decrypt(ciphertext);
        }
        catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException)
        {
            log.LogWarning("An SSO client secret could not be decrypted");
            return null;
        }
    }
}
