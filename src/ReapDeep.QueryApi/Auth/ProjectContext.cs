namespace ReapDeep.QueryApi.Auth;

public static class Roles
{
    public const string Owner = "owner";
    public const string Admin = "admin";
    public const string Editor = "editor";
    public const string Viewer = "viewer";
    public const string LegacyMember = "member";
    public const string Member = LegacyMember;

    public static readonly string[] All = [Owner, Admin, Editor, Viewer];
    public static readonly string[] InputAll = [Owner, Admin, Editor, Viewer, LegacyMember];

    public static string Normalize(string role) => role == LegacyMember ? Editor : role;

    public static bool CanManage(string? role) => role is Owner or Admin;

    public static bool CanEdit(string? role) => role is Owner or Admin or Editor;
}

public static class KeyScopes
{
    public const string Read = "read";
    public const string CatalogWrite = "catalog_write";
    public const string Server = "server";

    public static readonly string[] All = [Read, CatalogWrite, Server];
}

public sealed record ProjectContext(long ProjectId, string TimeZoneId, TimeZoneInfo TimeZone, string? Role, long? UserId, string? KeyScope = null, string? DataRegion = null)
{
    const string ItemKey = nameof(ProjectContext);

    public bool CanManage => Roles.CanManage(Role);

    public bool CanEdit => Roles.CanEdit(Role);

    public bool IsOwner => Role == Roles.Owner;

    public bool CanWriteCatalog => (UserId is not null && CanManage) || KeyScope == KeyScopes.CatalogWrite;

    public static ValueTask<ProjectContext?> BindAsync(HttpContext ctx) => ValueTask.FromResult(Get(ctx));

    public static ProjectContext? Get(HttpContext ctx) => ctx.Items[ItemKey] as ProjectContext;

    public static void Set(HttpContext ctx, ProjectContext project) => ctx.Items[ItemKey] = project;

    public static ProjectContext Create(long projectId, string timeZoneId, string? role, long? userId, ILogger log, string? keyScope = null, string? dataRegion = null)
    {
        if (TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var tz)) return new ProjectContext(projectId, timeZoneId, tz, role, userId, keyScope, dataRegion);
        log.LogWarning("Project {Project}: unknown time zone {TimeZone}, falling back to UTC", projectId, timeZoneId);
        return new ProjectContext(projectId, "UTC", TimeZoneInfo.Utc, role, userId, keyScope, dataRegion);
    }
}
