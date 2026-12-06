using ReapDeep.QueryApi.Auth;

namespace ReapDeep.QueryApi.Organization;

public enum MembershipError
{
    None,
    NotFound,
    OwnerOnly,
    LastOwner,
    InvalidProjectAccess,
}

public static class MembershipRules
{
    public static MembershipError CanAdd(string actorRole, string newRole) =>
        newRole == Roles.Owner && actorRole != Roles.Owner ? MembershipError.OwnerOnly : MembershipError.None;

    public static MembershipError CanChange(string actorRole, IReadOnlyDictionary<long, string> roles, long userId, string? newRole)
    {
        if (!roles.TryGetValue(userId, out var current)) return MembershipError.NotFound;
        if (actorRole != Roles.Owner && (current == Roles.Owner || newRole == Roles.Owner)) return MembershipError.OwnerOnly;
        if (current == Roles.Owner && newRole != Roles.Owner && roles.Values.Count(r => r == Roles.Owner) == 1) return MembershipError.LastOwner;
        return MembershipError.None;
    }

    public static MembershipError NormalizeAccess(string role, bool? allProjects, IReadOnlyList<long>? projectIds, out bool targetAllProjects,
        out long[] targetProjectIds)
    {
        targetAllProjects = false;
        targetProjectIds = [];
        if (role is Roles.Owner or Roles.Admin)
        {
            if (projectIds is { Count: > 0 }) return MembershipError.InvalidProjectAccess;
            targetAllProjects = true;
            return MembershipError.None;
        }
        if (projectIds is not null && allProjects is null) return MembershipError.InvalidProjectAccess;
        if (allProjects == true && projectIds is not null) return MembershipError.InvalidProjectAccess;
        if (allProjects == false && projectIds is null) return MembershipError.InvalidProjectAccess;
        targetAllProjects = allProjects ?? true;
        if (!targetAllProjects) targetProjectIds = [.. projectIds!.Distinct().Order()];
        return MembershipError.None;
    }
}
