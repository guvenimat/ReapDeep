namespace ReapDeep.QueryApi.Auth;

public sealed record MembershipEnforcementRecord(string Role, bool Enforced);

public static class SessionScope
{
    public static List<ProjectInfo> Filter(IReadOnlyList<ProjectInfo> projects, long? organizationId) =>
        organizationId is { } id ? [.. projects.Where(project => project.OrganizationId == id)] : [.. projects];
}
