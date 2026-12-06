using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.QueryApi.Sso;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.QueryApi.Auth;

public enum PasswordSignInOutcome
{
    SignedIn,
    InvalidCredentials,
    SsoRequired,
}

public sealed record PasswordSignInResult(PasswordSignInOutcome Outcome, MeResponse? Me);

public sealed class SessionService(AccountRepository accounts, AuthCache cache, AuthOptions options, RegionOptions regions, SsoRepository sso,
    ILogger<SessionService> log)
{
    public const string CookieName = "rd_session";
    readonly TimeSpan _lifetime = options.SessionLifetime;
    const int MaxTokenLength = 128;

    readonly bool _secureCookie = options.SecureCookie;

    public async ValueTask<MeResponse?> GetCurrentAsync(HttpContext ctx)
    {
        if (TokenHash(ctx.Request) is not { } hash) return null;
        var key = AuthCacheKeys.Session(hash);
        var (hit, cached) = await cache.GetAsync(key, AppJsonContext.Default.MeResponse);
        if (hit) return cached is { } cachedMe ? cachedMe with { CurrentRegion = regions.Current } : null;

        var me = await accounts.FindSessionAsync(hash, ctx.RequestAborted);
        if (me is not null) me = me with { CurrentRegion = regions.Current };
        await cache.SetAsync(key, me, AppJsonContext.Default.MeResponse, options.SessionCacheTtl, me?.User.Id);
        return me;
    }

    public ProjectContext? ResolveProject(MeResponse me, long projectId) =>
        me.Projects.FirstOrDefault(p => p.Id == projectId) is { } p
            ? ProjectContext.Create(p.Id, p.Timezone, p.Role, me.User.Id, log, dataRegion: p.DataRegion)
            : null;

    public async Task<PasswordSignInResult> SignInAsync(HttpContext ctx, string email, string password)
    {
        var ct = ctx.RequestAborted;
        var credentials = await accounts.FindCredentialsAsync(NormalizeEmail(email), ct);
        if (!PasswordHasher.Verify(password, credentials?.PasswordHash) || credentials is null)
            return new(PasswordSignInOutcome.InvalidCredentials, null);
        if (await sso.IsPasswordSignInBlockedAsync(credentials.Id, ct)) return new(PasswordSignInOutcome.SsoRequired, null);
        return new(PasswordSignInOutcome.SignedIn, await SignInUserAsync(ctx, credentials.Id));
    }

    public async Task<MeResponse?> SignInUserAsync(HttpContext ctx, long userId) => await SignInUserAsync(ctx, userId, "password", _lifetime);

    public async Task<MeResponse?> SignInUserAsync(HttpContext ctx, long userId, string authMethod, TimeSpan lifetime)
    {
        var ct = ctx.RequestAborted;
        var token = AuthTokens.NewToken();
        var hash = AuthTokens.Hash(token);
        var expires = DateTime.UtcNow + lifetime;
        await accounts.CreateSessionAsync(userId, hash, expires, authMethod, ct);
        ctx.Response.Cookies.Append(CookieName, token, CookieOptions(expires));
        return await accounts.FindSessionAsync(hash, ct) is { } me ? me with { CurrentRegion = regions.Current } : null;
    }

    public async Task SignOutAsync(HttpContext ctx)
    {
        if (TokenHash(ctx.Request) is { } hash)
        {
            await accounts.DeleteSessionAsync(hash, ctx.RequestAborted);
            await cache.RemoveAsync(AuthCacheKeys.Session(hash));
        }
        ctx.Response.Cookies.Delete(CookieName, CookieOptions(null));
    }

    public async Task<bool> ChangePasswordAsync(HttpContext ctx, long userId, string currentPassword, string newPassword)
    {
        var changed = await accounts.ChangePasswordAsync(userId, stored => PasswordHasher.Verify(currentPassword, stored),
            PasswordHasher.Hash(newPassword), TokenHash(ctx.Request) ?? "", ctx.RequestAborted);
        if (changed) await InvalidateUserAsync(userId);
        return changed;
    }

    public Task InvalidateUserAsync(long userId) => cache.RemoveUserAsync(userId);

    public void ClearCookie(HttpContext ctx) => ctx.Response.Cookies.Delete(CookieName, CookieOptions(null));

    public static string NormalizeEmail(string email) =>
        email.Trim().ToLowerInvariant();

    CookieOptions CookieOptions(DateTime? expires) => new()
    {
        HttpOnly = true,
        Secure = _secureCookie,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        Expires = expires,
    };

    static string? TokenHash(HttpRequest req) =>
        req.Cookies.TryGetValue(CookieName, out var token) && token is { Length: > 0 and <= MaxTokenLength } ? AuthTokens.Hash(token) : null;

}
