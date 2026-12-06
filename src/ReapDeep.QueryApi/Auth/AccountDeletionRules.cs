namespace ReapDeep.QueryApi.Auth;

public static class AccountDeletionRules
{
    public static bool IsLastOwner(string role, long members, long owners) => role == Roles.Owner && owners == 1 && members > 1;

    public static bool IsSoleMember(long members) => members == 1;
}
