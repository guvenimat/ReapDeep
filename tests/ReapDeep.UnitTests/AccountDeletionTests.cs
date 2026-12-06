using ReapDeep.QueryApi.Auth;

namespace ReapDeep.UnitTests;

public class AccountDeletionTests
{
    [Theory]
    [InlineData(Roles.Owner, 2, 1, true)]
    [InlineData(Roles.Owner, 2, 2, false)]
    [InlineData(Roles.Admin, 2, 1, false)]
    [InlineData(Roles.Editor, 2, 1, false)]
    [InlineData(Roles.Owner, 1, 1, false)]
    public void Last_owner_with_other_members_is_blocked(string role, long members, long owners, bool expected) =>
        Assert.Equal(expected, AccountDeletionRules.IsLastOwner(role, members, owners));

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void Sole_member_is_detected(long members, bool expected) =>
        Assert.Equal(expected, AccountDeletionRules.IsSoleMember(members));
}
