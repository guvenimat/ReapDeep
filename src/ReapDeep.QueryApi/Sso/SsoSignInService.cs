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
        if (target is not { Issuer: { Length: > 0 } issuer, ClientId: { Length: > 0 } clientId }) return new(SsoStartOutcome.DomainNotConfigured, null);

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

        ctx.Response.Cookies.Append(BindingCookie, binding, new CookieOptions
        {
            HttpOnly = true,
            Secure = auth.SecureCookie,
            SameSite = SameSiteMode.Lax,
            Path = "/api/v1/auth/sso",
            MaxAge = options.TransactionLifetime,
        });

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
            var provision = await sso.ProvisionAsync(transaction.OrganizationId, issuer, result.Claims.Subject, email, name, ct);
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

    IResult Failure(long? organizationId, long userId, string code)
    {
        log.LogInformation("SSO sign-in organization {OrganizationId} user {UserId}: {Outcome}", organizationId ?? 0, userId, code);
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
