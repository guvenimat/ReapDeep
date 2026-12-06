using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Organization;

public static class MemberEndpoints
{
    public static void MapMembers(this RouteGroupBuilder api)
    {
        api.MapGet("/members", List).RequireUser().AllowAnyRegion();
        api.MapPost("/members", Add).RequireManager();
        api.MapPatch("/members/{userId:long}", Update).RequireManager();
        api.MapPost("/members/{userId:long}/invite", Resend).RequireManager();
        api.MapPost("/members/{userId:long}/link", Link).RequireManager();
        api.MapDelete("/members/{userId:long}", Remove).RequireUser();
    }

    static async Task<IResult> List(ProjectContext project, MemberRepository members, CancellationToken ct) =>
        ApiResults.Ok(new MembersResponse(await members.ListAsync(project.ProjectId, ct)), AppJsonContext.Default.MembersResponse);

    static async Task<IResult> Add(AddMemberRequest req, ProjectContext project, MemberRepository members, SessionService sessions, AccountMailer mailer,
        CancellationToken ct)
    {
        var email = SessionService.NormalizeEmail(req.Email ?? "");
        Ensure.That(email.Length is >= 3 and <= 254 && email.Contains('@'), OrganizationErrors.ValidEmailRequired);
        var role = Roles.Normalize(Ensure.OneOf(req.Role ?? Roles.Editor, "role", Roles.InputAll));
        var name = string.IsNullOrWhiteSpace(req.Name) ? email.Split('@')[0] : Ensure.NotBlank(req.Name, "name", 100);
        if (MembershipRules.CanAdd(project.Role!, role) != MembershipError.None) return ApiResults.Forbidden(OrganizationErrors.OnlyOwnersAddOwners);
        if (req.Password is not null) Ensure.That(PasswordHasher.IsValidLength(req.Password), AuthErrors.PasswordLength);

        var hash = req.Password is null ? null : PasswordHasher.Hash(req.Password);
        var (result, userId) = await members.AddAsync(project.ProjectId, email, name, hash, role, ct);
        if (result == AddMemberResult.AlreadyMember) return ApiResults.Conflict(OrganizationErrors.UserAlreadyMember);
        await sessions.InvalidateUserAsync(userId);
        var row = (await members.GetAsync(project.ProjectId, userId, ct))!;
        if (!row.Pending) return ApiResults.Created(row, AppJsonContext.Default.MemberRow);
        if (mailer.CanSend)
        {
            if (await mailer.SendInviteAsync(project.ProjectId, project.UserId!.Value, userId, row.Email, ct) is { } error)
                return ApiResults.Error(StatusCodes.Status502BadGateway, OrganizationErrors.MemberAddedButInvitationEmailFailed(error));
            return ApiResults.Created(row, AppJsonContext.Default.MemberRow);
        }
        var link = await mailer.CreateLinkAsync(userId, AuthTokens.Invite, ct);
        return ApiResults.Created(row with { InviteLink = link.Link }, AppJsonContext.Default.MemberRow);
    }

    static async Task<IResult> Resend(long userId, ProjectContext project, MemberRepository members, AccountMailer mailer, CancellationToken ct)
    {
        if (await members.GetAsync(project.ProjectId, userId, ct) is not { } row) return ApiResults.NotFound(OrganizationErrors.MemberNotFound);
        if (!row.Pending) return ApiResults.Conflict(OrganizationErrors.MemberAlreadySetPassword);
        if (!mailer.CanSend) return ApiResults.Error(StatusCodes.Status503ServiceUnavailable, OrganizationErrors.SmtpServerConfiguredInvitations);
        return await mailer.SendInviteAsync(project.ProjectId, project.UserId!.Value, userId, row.Email, ct) is { } error
            ? ApiResults.Error(StatusCodes.Status502BadGateway, OrganizationErrors.InvitationEmailFailed(error))
            : Results.NoContent();
    }

    static async Task<IResult> Link(long userId, ProjectContext project, MemberRepository members, AccountMailer mailer, CancellationToken ct)
    {
        if (userId == project.UserId) return ApiResults.BadRequest(OrganizationErrors.ChangeOwnPasswordAccountInstead);
        if (await members.GetAsync(project.ProjectId, userId, ct) is not { } row) return ApiResults.NotFound(OrganizationErrors.MemberNotFound);
        if (row.Role == Roles.Owner && project.Role != Roles.Owner) return ApiResults.Forbidden(OrganizationErrors.OnlyOwnersLinkOwners);
        var purpose = row.Pending ? AuthTokens.Invite : AuthTokens.Reset;
        var link = await mailer.CreateLinkAsync(userId, purpose, ct);
        return link.Link is null
            ? ApiResults.Error(StatusCodes.Status429TooManyRequests, OrganizationErrors.TooManyLinksMemberLastHour)
            : ApiResults.Ok(new MemberLink(purpose, link.Link, link.ExpiresAt), AppJsonContext.Default.MemberLink);
    }

    static async Task<IResult> Update(long userId, MemberUpdateRequest req, ProjectContext project, MemberRepository members, SessionService sessions,
        CancellationToken ct)
    {
        var role = req.Role is null ? null : Roles.Normalize(Ensure.OneOf(req.Role, "role", Roles.InputAll));
        if (role is null && req.AllProjects is null && req.ProjectIds is null)
        {
            return await members.GetAsync(project.ProjectId, userId, ct) is { } current
                ? ApiResults.Ok(current, AppJsonContext.Default.MemberRow)
                : ApiResults.NotFound(OrganizationErrors.MemberNotFound);
        }
        if (await Change(project, members, sessions, userId, false, role, req.AllProjects, req.ProjectIds, ct) is { } error) return error;
        return ApiResults.Ok((await members.GetAsync(project.ProjectId, userId, ct))!, AppJsonContext.Default.MemberRow);
    }

    static async Task<IResult> Remove(long userId, ProjectContext project, MemberRepository members, SessionService sessions, CancellationToken ct)
    {
        if (userId != project.UserId && !project.CanManage) return ApiResults.Forbidden(OrganizationErrors.ActionRequiresOwnerAdminRole);
        return await Change(project, members, sessions, userId, true, null, null, null, ct) ?? Results.NoContent();
    }

    static async Task<IResult?> Change(ProjectContext project, MemberRepository members, SessionService sessions, long userId, bool remove, string? role,
        bool? allProjects, List<long>? projectIds, CancellationToken ct)
    {
        var result = await members.ChangeAsync(project.ProjectId, project.Role!, userId, remove, role, allProjects, projectIds, ct);
        if (result.Error == MembershipError.None) await sessions.InvalidateUserAsync(userId);
        return result.Error switch
        {
            MembershipError.None => null,
            MembershipError.NotFound => ApiResults.NotFound(OrganizationErrors.MemberNotFound),
            MembershipError.OwnerOnly => ApiResults.Forbidden(OrganizationErrors.OnlyOwnersChangeOwners),
            MembershipError.InvalidProjectAccess => ApiResults.BadRequest(OrganizationErrors.InvalidProjectAccess),
            _ => ApiResults.Conflict(OrganizationErrors.OrganizationNeedsLeastOwner),
        };
    }
}
