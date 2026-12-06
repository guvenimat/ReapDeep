using System.Security.Cryptography;
using System.Text;
using ReapDeep.QueryApi.Auth;

namespace ReapDeep.QueryApi.Sso;

public enum SsoStartOutcome
{
    Started,
    DomainNotConfigured,
    Unavailable,
    DiscoveryFailed,
}

public readonly record struct SsoStartResult(SsoStartOutcome Outcome, SsoStartResponse? Response);

public sealed class SsoSignInService(SsoRepository repository, SsoService sso, OidcClient oidc, SsoTransactionStore transactions, SsoOptions options,
    AuthOptions auth, SessionService sessions, ILogger<SsoSignInService> log)
{
    public const string BindingCookie = "rd_sso";

    public async Task<SsoStartResult> StartAsync(SsoStartRequest request, HttpContext ctx, CancellationToken ct)
    {
        var email = SsoRules.NormalizeEmail(request.Email);
        var domain = SsoRules.DomainOfEmail(email);
        var target = await repository.FindOrganizationByDomainAsync(domain, ct);
        if (target is not { Issuer: { Length: > 0 } }) return new(SsoStartOutcome.DomainNotConfigured, null);
        return target.Protocol switch
        {
            "oidc" => await StartOidcAsync(request, target, email, ctx, ct),
            "saml" => await StartSamlAsync(request, target, email, ctx, ct),
            _ => new(SsoStartOutcome.Unavailable, null),
        };
    }

    async Task<SsoStartResult> StartOidcAsync(SsoStartRequest request, SsoRepository.SsoOrganizationRecord target, string email, HttpContext ctx,
        CancellationToken ct)
    {
        if (target.ClientId is not { Length: > 0 } clientId) return new(SsoStartOutcome.DomainNotConfigured, null);
        var issuer = target.Issuer!;
        OidcDiscovery discovery;
        try
        {
            discovery = await oidc.GetDiscoveryAsync(issuer, refresh: false, ct);
        }
        catch (Exception ex) when (ex is SsoDiscoveryException or SsoHttpException)
        {
            return new(SsoStartOutcome.DiscoveryFailed, null);
        }

        var state = SsoRules.NewSecret();
        var nonce = SsoRules.NewSecret();
        var verifier = SsoRules.NewSecret(32);
        var binding = SsoRules.NewSecret();
        var transaction = new SsoTransaction(target.OrganizationId, issuer, clientId, nonce, verifier, SsoTransactionStore.Hash(binding),
            SsoRules.SanitizeReturnTo(request.ReturnTo), email);
        if (!await transactions.SetAsync(state, transaction, options.TransactionLifetime)) return new(SsoStartOutcome.Unavailable, null);

        AppendBindingCookie(ctx, binding);

        var query = string.Join("&", new (string Name, string Value)[]
        {
            ("response_type", "code"),
            ("client_id", clientId),
            ("redirect_uri", sso.CallbackUrl),
            ("scope", "openid email profile"),
            ("state", state),
            ("nonce", nonce),
            ("code_challenge", SsoRules.Challenge(verifier)),
            ("code_challenge_method", "S256"),
            ("login_hint", email),
        }.Select(pair => $"{pair.Name}={Uri.EscapeDataString(pair.Value)}"));
        var separator = discovery.AuthorizationEndpoint.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return new(SsoStartOutcome.Started, new SsoStartResponse(discovery.AuthorizationEndpoint + separator + query));
    }

    async Task<SsoStartResult> StartSamlAsync(SsoStartRequest request, SsoRepository.SsoOrganizationRecord target, string email, HttpContext ctx,
        CancellationToken ct)
    {
        if (target.IdpSsoUrl is not { Length: > 0 } idpSsoUrl) return new(SsoStartOutcome.DomainNotConfigured, null);
        var requestId = "_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var relayState = SsoRules.NewSecret();
        var binding = SsoRules.NewSecret();
        var transaction = new SamlTransaction(target.OrganizationId, target.Issuer!, requestId, SsoTransactionStore.Hash(binding),
            SsoRules.SanitizeReturnTo(request.ReturnTo), email);
        if (!await transactions.SetSamlAsync(relayState, transaction, options.TransactionLifetime)) return new(SsoStartOutcome.Unavailable, null);

        AppendBindingCookie(ctx, binding);

        var xml = SamlRequest.BuildAuthnRequest(sso.SamlSpEntityId, sso.SamlAcsUrl, idpSsoUrl, requestId, DateTimeOffset.UtcNow);
        return new(SsoStartOutcome.Started, new SsoStartResponse(SamlRequest.RedirectUrl(idpSsoUrl, SamlRequest.Encode(xml), relayState)));
    }

    void AppendBindingCookie(HttpContext ctx, string binding) =>
        ctx.Response.Cookies.Append(BindingCookie, binding, new CookieOptions
        {
            HttpOnly = true,
            Secure = auth.SecureCookie,
            SameSite = SameSiteMode.Lax,
            Path = "/api/v1/auth/sso",
            MaxAge = options.TransactionLifetime,
        });

    public async Task<IResult> CallbackAsync(HttpContext ctx, CancellationToken ct)
    {
        var state = ctx.Request.Query["state"].ToString();
        SsoTransaction? transaction = state.Length is > 0 and <= 512 ? await transactions.TakeAsync(state) : null;
        var binding = ctx.Request.Cookies[BindingCookie];
        DeleteBindingCookie(ctx);
        if (transaction is null) return Failure(null, 0, "expired");
        if (binding is null || !BindingMatches(binding, transaction.BindingHash)) return Failure(transaction.OrganizationId, 0, "invalid_state");
        if (ctx.Request.Query.ContainsKey("error")) return Failure(transaction.OrganizationId, 0, "idp_error");
        var code = ctx.Request.Query["code"].ToString();
        if (code.Length == 0) return Failure(transaction.OrganizationId, 0, "idp_error");

        try
        {
            var config = await sso.GetConfigAsync(transaction.OrganizationId, ct);
            if (config is not { Enabled: true, Issuer: { } issuer, ClientId: { } clientId } ||
                config.Issuer != transaction.Issuer || config.ClientId != transaction.ClientId)
                return Failure(transaction.OrganizationId, 0, "other");
            var secret = sso.DecryptSecret(config.ClientSecretEncrypted);
            if (secret is null) return Failure(transaction.OrganizationId, 0, "other");

            var discovery = await oidc.GetDiscoveryAsync(issuer, refresh: false, ct);
            var idToken = await oidc.ExchangeCodeAsync(discovery, clientId, secret, code, sso.CallbackUrl, transaction.Verifier, ct);
            var result = await oidc.ValidateIdTokenAsync(discovery, issuer, clientId, transaction.Nonce, idToken, ct);
            if (result.Failure is IdTokenFailure.EmailMissing or IdTokenFailure.EmailNotVerified)
                return Failure(transaction.OrganizationId, 0, "email_not_allowed");
            if (result.Failure != IdTokenFailure.None || result.Claims is null) return Failure(transaction.OrganizationId, 0, "other");

            var email = SessionService.NormalizeEmail(result.Claims.Email);
            if (!await repository.IsDomainAllowedAsync(transaction.OrganizationId, SsoRules.DomainOfEmail(email), ct))
                return Failure(transaction.OrganizationId, 0, "email_not_allowed");

            var name = string.IsNullOrWhiteSpace(result.Claims.Name) ? email.Split('@')[0] : result.Claims.Name.Trim();
            if (name.Length > 100) name = name[..100];
            var provision = await sso.ProvisionAsync(transaction.OrganizationId, "oidc", issuer, result.Claims.Subject, email, name, ct);
            if (provision.Outcome == SsoProvisionOutcome.SsoDisabled) return Failure(transaction.OrganizationId, 0, "other");
            if (provision.Outcome == SsoProvisionOutcome.NotAMember) return Failure(transaction.OrganizationId, provision.UserId, "not_a_member");
            if (await sessions.SignInUserAsync(ctx, provision.UserId, "oidc", options.SessionLifetime, transaction.OrganizationId) is null)
                return Failure(transaction.OrganizationId, provision.UserId, "other");

            log.LogInformation("SSO sign-in organization {OrganizationId} user {UserId}: signed_in", transaction.OrganizationId, provision.UserId);
            return Results.Redirect(transaction.ReturnTo);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is SsoDiscoveryException or SsoTokenException or SsoHttpException)
        {
            return Failure(transaction.OrganizationId, 0, "other");
        }
        catch (Exception ex)
        {
            log.LogInformation("SSO sign-in organization {OrganizationId}: {Outcome} ({ErrorType})", transaction.OrganizationId, "error", ex.GetType().Name);
            return Failure(transaction.OrganizationId, 0, "other");
        }
    }

    public async Task<IResult> AcsAsync(HttpContext ctx, CancellationToken ct)
    {
        SamlTransaction? transaction = null;
        try
        {
            return await AcsCoreAsync(ctx, ct, taken => transaction = taken);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.LogInformation("SAML ACS organization {OrganizationId}: {Outcome} ({ErrorType})", transaction?.OrganizationId ?? 0, "error",
                ex.GetType().Name);
            return Failure(transaction?.OrganizationId, 0, "other");
        }
    }

    async Task<IResult> AcsCoreAsync(HttpContext ctx, CancellationToken ct, Action<SamlTransaction> onTransaction)
    {
        IFormCollection form;
        try
        {
            form = await ctx.Request.ReadFormAsync(ct);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return Failure(null, 0, "invalid_response", SamlFailure.MalformedXml);
        }

        var relayState = form["RelayState"].ToString();
        var transaction = relayState.Length is > 0 and <= 512 ? await transactions.TakeSamlAsync(relayState) : null;
        if (transaction is null) return Failure(null, 0, "expired");
        onTransaction(transaction);

        var encoded = form["SAMLResponse"].ToString();
        if (!TryDecode(encoded, out var response))
            return Failure(transaction.OrganizationId, 0, "invalid_response", SamlFailure.MalformedXml);

        var config = await sso.GetSamlConfigAsync(transaction.OrganizationId, ct);
        if (config is not { Enabled: true, Issuer: { } issuer } || !string.Equals(issuer, transaction.IdpEntityId, StringComparison.Ordinal))
            return Failure(transaction.OrganizationId, 0, "other");
        using var certificate = SamlRules.TryLoadCertificate(config.IdpCertificate);
        if (certificate is null) return Failure(transaction.OrganizationId, 0, "other");

        var validation = SamlResponseValidator.Validate(response, new SamlValidationExpectations(transaction.IdpEntityId, sso.SamlSpEntityId,
            sso.SamlAcsUrl, transaction.RequestId, certificate, DateTimeOffset.UtcNow, options.ClockSkew));
        if (!validation.Succeeded)
            return Failure(transaction.OrganizationId, 0, MapFailure(validation.Failure), validation.Failure);
        var assertion = validation.Assertion!;

        if (!await transactions.TryRecordAssertionAsync(transaction.OrganizationId, transaction.IdpEntityId, assertion.AssertionId,
                assertion.NotOnOrAfter, options.ClockSkew))
            return Failure(transaction.OrganizationId, 0, "invalid_response", SamlFailure.Replay);

        if (!await repository.IsDomainAllowedAsync(transaction.OrganizationId, SsoRules.DomainOfEmail(assertion.Email), ct))
            return Failure(transaction.OrganizationId, 0, "email_not_allowed");

        var name = string.IsNullOrWhiteSpace(assertion.Name) ? assertion.Email.Split('@')[0] : assertion.Name.Trim();
        if (name.Length > 100) name = name[..100];
        var provision = await sso.ProvisionAsync(transaction.OrganizationId, "saml", transaction.IdpEntityId, assertion.Subject, assertion.Email,
            name, ct);
        if (provision.Outcome == SsoProvisionOutcome.SsoDisabled) return Failure(transaction.OrganizationId, 0, "other");
        if (provision.Outcome == SsoProvisionOutcome.NotAMember)
            return Failure(transaction.OrganizationId, provision.UserId, "not_a_member");

        var ticket = SsoRules.NewSecret();
        if (!await transactions.SetCompletionAsync(ticket, new SamlCompletion(transaction.OrganizationId, provision.UserId, transaction.BindingHash,
                transaction.ReturnTo)))
            return Failure(transaction.OrganizationId, provision.UserId, "other");

        log.LogInformation("SAML sign-in organization {OrganizationId} user {UserId}: {Outcome}", transaction.OrganizationId, provision.UserId,
            "signed_in");
        return Results.Redirect("/api/v1/auth/sso/saml/complete?ticket=" + Uri.EscapeDataString(ticket));
    }

    public async Task<IResult> CompleteAsync(HttpContext ctx, CancellationToken ct)
    {
        SamlCompletion? completion = null;
        try
        {
            return await CompleteCoreAsync(ctx, ct, taken => completion = taken);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.LogInformation("SAML completion organization {OrganizationId}: {Outcome} ({ErrorType})", completion?.OrganizationId ?? 0, "error",
                ex.GetType().Name);
            return Failure(completion?.OrganizationId, 0, "other");
        }
    }

    async Task<IResult> CompleteCoreAsync(HttpContext ctx, CancellationToken ct, Action<SamlCompletion> onCompletion)
    {
        var ticket = ctx.Request.Query["ticket"].ToString();
        var completion = ticket.Length is > 0 and <= 512 ? await transactions.TakeCompletionAsync(ticket) : null;
        var binding = ctx.Request.Cookies[BindingCookie];
        DeleteBindingCookie(ctx);
        if (completion is null) return Failure(null, 0, "expired");
        onCompletion(completion);
        if (binding is null || !BindingMatches(binding, completion.BindingHash))
            return Failure(completion.OrganizationId, 0, "invalid_state");
        if (await sessions.SignInUserAsync(ctx, completion.UserId, "saml", options.SessionLifetime, completion.OrganizationId) is null)
            return Failure(completion.OrganizationId, completion.UserId, "other");

        log.LogInformation("SAML sign-in organization {OrganizationId} user {UserId}: {Outcome}", completion.OrganizationId, completion.UserId,
            "signed_in");
        return Results.Redirect(completion.ReturnTo);
    }

    static bool TryDecode(string encoded, out byte[] bytes)
    {
        bytes = [];
        if (encoded.Length is 0 or > 400_000) return false;
        var text = string.Concat(encoded.Where(character => !char.IsWhiteSpace(character)));
        var buffer = new byte[256 * 1024];
        if (!Convert.TryFromBase64String(text, buffer, out var written)) return false;
        bytes = buffer[..written];
        return true;
    }

    static string MapFailure(SamlFailure failure) => failure switch
    {
        SamlFailure.StatusNotSuccess => "idp_error",
        SamlFailure.EmailMissing or SamlFailure.EmailInvalid or SamlFailure.EmailAttributeInvalid => "email_not_allowed",
        _ => "invalid_response",
    };

    IResult Failure(long? organizationId, long userId, string code, SamlFailure? rule = null)
    {
        log.LogInformation("SSO sign-in organization {OrganizationId} user {UserId}: {Outcome} ({Rule})", organizationId ?? 0, userId, code,
            rule?.ToString() ?? "none");
        return Results.Redirect("/#/login?sso_error=" + code);
    }

    static bool BindingMatches(string binding, string expectedHex)
    {
        byte[] expected;
        try
        {
            expected = Convert.FromHexString(expectedHex);
        }
        catch (FormatException)
        {
            return false;
        }
        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(binding));
        return actual.Length == expected.Length && CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    void DeleteBindingCookie(HttpContext ctx) =>
        ctx.Response.Cookies.Delete(BindingCookie, new CookieOptions
        {
            HttpOnly = true,
            Secure = auth.SecureCookie,
            SameSite = SameSiteMode.Lax,
            Path = "/api/v1/auth/sso",
        });
}
