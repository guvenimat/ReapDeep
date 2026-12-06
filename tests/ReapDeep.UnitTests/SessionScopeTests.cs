using ReapDeep.QueryApi.Auth;

namespace ReapDeep.UnitTests;

public class SessionScopeTests
{
    static ProjectInfo Project(long id, long organizationId) =>
        new(id, $"Project {id}", organizationId, $"Organization {organizationId}", "viewer", "UTC", "eu");

    [Fact]
    public void A_password_session_keeps_every_project()
    {
        ProjectInfo[] projects = [Project(1, 1), Project(2, 2)];
        Assert.Equal(projects, SessionScope.Filter(projects, null));
    }

    [Fact]
    public void An_sso_session_only_keeps_projects_of_its_organization()
    {
        ProjectInfo[] projects = [Project(1, 1), Project(2, 2), Project(3, 1)];
        Assert.Equal([projects[0], projects[2]], SessionScope.Filter(projects, 1));
    }
}
