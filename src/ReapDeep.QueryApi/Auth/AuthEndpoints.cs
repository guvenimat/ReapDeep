using ReapDeep.Analytics;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Auth;

public static class AuthEndpoints
{
    public const string LoginRateLimit = "login";
    public const string AccountRateLimit = "account";

    public static void MapAuth(this RouteGroupBuilder group)
    {
        group.MapPost("/login", Login).RequireRateLimiting(LoginRateLimit);
        group.MapPost("/logout", Logout);
        group.MapGet("/me", Me);
        group.MapPost("/password", ChangePassword);
        group.MapPost("/password/forgot", ForgotPassword).RequireRateLimiting(AccountRateLimit);
        group.MapPost("/token", TokenInfo).RequireRateLimiting(AccountRateLimit);
        group.MapPost("/password/reset", ResetPassword).RequireRateLimiting(AccountRateLimit);
        group.MapPost("/account/delete", DeleteAccount).RequireRateLimiting(LoginRateLimit);
        ReapDeep.QueryApi.Sso.SsoEndpoints.MapSsoAuth(group);
    }

    static async Task<IResult> ForgotPassword(ForgotPasswordRequest req, AccountMailer mailer, AuthTokenRepository tokens,
        ReapDeep.QueryApi.Sso.SsoRepository sso, CancellationToken ct)
    {
        var email = SessionService.NormalizeEmail(req.Email ?? "");
        Ensure.That(email.Length is >= 3 and <= 254 && email.Contains('@'), AuthErrors.ValidEmailRequired);
        if (await tokens.FindUserIdAsync(email, ct) is { } userId && await sso.IsPasswordSignInBlockedAsync(userId, ct)) return Results.Accepted();
        if (!mailer.CanSend) return ApiResults.Error(StatusCodes.Status503ServiceUnavailable, AuthErrors.PasswordResetEmailAvailableSmtpServer);
        mailer.QueueReset(email);
        return Results.Accepted();
    }

    static async Task<IResult> TokenInfo(AuthTokenRequest req, AuthTokenRepository tokens, CancellationToken ct)
    {
        if (!AuthTokens.IsWellFormed(req.Token)) return ApiResults.BadRequest(AuthErrors.InvalidLink);
        return await tokens.PeekAsync(AuthTokens.Hash(req.Token!), ct) is { } info
            ? ApiResults.Ok(new AuthTokenInfo(info.Email, info.Purpose), AppJsonContext.Default.AuthTokenInfo)
            : ApiResults.BadRequest(AuthErrors.InvalidLink);
    }

    static async Task<IResult> ResetPassword(ResetPasswordRequest req, HttpContext ctx, AuthTokenRepository tokens, SessionService sessions,
        ReapDeep.QueryApi.Sso.SsoRepository sso, CancellationToken ct)
    {
        Ensure.That(PasswordHasher.IsValidLength(req.NewPassword), AuthErrors.PasswordLength);
        if (!AuthTokens.IsWellFormed(req.Token)) return ApiResults.BadRequest(AuthErrors.InvalidLink);
        var hash = AuthTokens.Hash(req.Token!);
        if (await tokens.PeekAsync(hash, ct) is { } info && await sso.IsPasswordSignInBlockedAsync(info.UserId, ct))
            return ApiResults.Forbidden(AuthErrors.SsoRequired);
        if (await tokens.ConsumeAsync(hash, PasswordHasher.Hash(req.NewPassword!), ct) is not { } userId)
            return ApiResults.BadRequest(AuthErrors.InvalidLink);
        await sessions.InvalidateUserAsync(userId);
        return await sessions.SignInUserAsync(ctx, userId) is { } me
            ? ApiResults.Ok(WithPlatformRole(me, ctx), AppJsonContext.Default.MeResponse)
            : ApiResults.Unauthorized(AuthErrors.NotSignedIn);
    }

    static async Task<IResult> DeleteAccount(AccountDeletionRequest req, HttpContext ctx, SessionService sessions,
        AccountDeletionRepository deletions, ApiKeyAuthenticator apiKeys, CancellationToken ct)
    {
        if (await sessions.GetCurrentAsync(ctx) is not { } me) return ApiResults.Unauthorized(AuthErrors.NotSignedIn);
        var email = SessionService.NormalizeEmail(req.ConfirmEmail ?? "");
        Ensure.That(email.Length is >= 3 and <= 254 && email.Contains('@'), AuthErrors.ValidEmailRequired);
        var result = await deletions.DeleteAsync(me.User.Id, email, stored => PasswordHasher.Verify(req.Password ?? "", stored),
            req.DeleteOrganizations == true, ct);
        switch (result.Outcome)
        {
            case AccountDeletionOutcome.NotSignedIn:
                return ApiResults.Unauthorized(AuthErrors.NotSignedIn);
            case AccountDeletionOutcome.EmailMismatch:
                return ApiResults.BadRequest(AuthErrors.AccountEmailConfirmationMismatch);
            case AccountDeletionOutcome.PasswordIncorrect:
                return ApiResults.Forbidden(AuthErrors.AccountPasswordIncorrect);
            case AccountDeletionOutcome.LastOwner:
                return ApiResults.Conflict(AuthErrors.AccountLastOwner(string.Join(", ", result.Organizations)));
            case AccountDeletionOutcome.SoleMemberOrganizations:
                return ApiResults.Conflict(AuthErrors.AccountSoleMemberOrganizations(string.Join(", ", result.Organizations)));
        }

        await sessions.InvalidateUserAsync(me.User.Id);
        foreach (var keyHash in result.KeyHashes) await apiKeys.InvalidateAsync(keyHash);
        sessions.ClearCookie(ctx);
        return ApiResults.Ok(new AccountDeletionResponse(result.ApiKeysCreated), AppJsonContext.Default.AccountDeletionResponse);
    }

    static async Task<IResult> Login(LoginRequest req, HttpContext ctx, SessionService sessions)
    {
        if (string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrEmpty(req.Password) || req.Password.Length > PasswordHasher.MaxLength)
            return ApiResults.BadRequest(AuthErrors.EmailPasswordRequired);
        var result = await sessions.SignInAsync(ctx, req.Email, req.Password);
        return result.Outcome switch
        {
            PasswordSignInOutcome.SignedIn => ApiResults.Ok(WithPlatformRole(result.Me!, ctx), AppJsonContext.Default.MeResponse),
            PasswordSignInOutcome.SsoRequired => ApiResults.Forbidden(AuthErrors.SsoRequired),
            _ => ApiResults.Unauthorized(AuthErrors.InvalidEmailPassword),
        };
    }

    static async Task<IResult> Logout(HttpContext ctx, SessionService sessions)
    {
        await sessions.SignOutAsync(ctx);
        return Results.NoContent();
    }

    static async Task<IResult> Me(HttpContext ctx, SessionService sessions) =>
        await sessions.GetCurrentAsync(ctx) is { } me
            ? ApiResults.Ok(WithPlatformRole(me, ctx), AppJsonContext.Default.MeResponse)
            : ApiResults.Unauthorized(AuthErrors.NotSignedIn);

    static async Task<IResult> ChangePassword(PasswordChangeRequest req, HttpContext ctx, SessionService sessions,
        ReapDeep.QueryApi.Sso.SsoRepository sso, CancellationToken ct)
    {
        if (await sessions.GetCurrentAsync(ctx) is not { } me) return ApiResults.Unauthorized(AuthErrors.NotSignedIn);
        if (await sso.IsPasswordSignInBlockedAsync(me.User.Id, ct)) return ApiResults.Forbidden(AuthErrors.SsoRequired);
        Ensure.That(!string.IsNullOrEmpty(req.CurrentPassword), AuthErrors.CurrentPasswordRequired);
        Ensure.That(PasswordHasher.IsValidLength(req.NewPassword), AuthErrors.PasswordLength);
        return await sessions.ChangePasswordAsync(ctx, me.User.Id, req.CurrentPassword, req.NewPassword)
            ? Results.NoContent()
            : ApiResults.BadRequest(AuthErrors.CurrentPasswordIncorrect);
    }

    static MeResponse WithPlatformRole(MeResponse me, HttpContext ctx)
    {
        var role = ctx.RequestServices.GetRequiredService<ReapDeep.QueryApi.Ai.PlatformAdmins>().RoleOf(me.User.Email);
        return me with { PlatformAdmin = role == ReapDeep.QueryApi.Ai.PlatformAdmins.Admin, PlatformRole = role };
    }
}
