using System.Globalization;
using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;

namespace ReapDeep.QueryApi.Scim;

public sealed record ScimUserResult(ScimUserResource? User, ScimProblem? Problem);

public sealed class ScimService(ScimRepository repository, ScimOptions options, AuthOptions auth, SessionService sessions, ILogger<ScimService> log)
{
    const int VisiblePrefixLength = 12;

    public string BaseUrl => auth.PublicBaseUrl + "/scim/v2";

    public async Task<ScimTokenRecordResult> AuthenticateAsync(HttpRequest request, CancellationToken ct)
    {
        var token = ScimRules.BearerToken(request);
        if (token is null) return new(null);
        var found = await repository.FindTokenAsync(ScimRules.Hash(token), ct);
        if (found is null) return new(null);
        await repository.TouchTokenAsync(found.Id, options.LastUsedUpdateSeconds, ct);
        return new(found);
    }

    public Task<long> OrganizationIdAsync(long projectId, CancellationToken ct) => repository.OrganizationIdAsync(projectId, ct);

    public Task<List<ScimTokenRow>> ListTokensAsync(long organizationId, CancellationToken ct) => repository.ListTokensAsync(organizationId, ct);

    public async Task<(ScimTokenRow? Token, string? Secret, bool LimitReached)> CreateTokenAsync(long organizationId, string name, long createdBy,
        CancellationToken ct)
    {
        var secret = ScimRules.NewToken();
        var row = await repository.CreateTokenAsync(organizationId, name, ScimRules.Hash(secret), secret[..VisiblePrefixLength], createdBy,
            options.MaxTokensPerOrganization, ct);
        if (row is null)
        {
            log.LogInformation("SCIM token create for organization {OrganizationId} rejected: {Outcome}", organizationId, "limit");
            return (null, null, true);
        }
        log.LogInformation("SCIM token {TokenId} created for organization {OrganizationId}", row.Id, organizationId);
        return (new ScimTokenRow(row.Id, row.Name, row.Prefix, row.CreatedAt, row.LastUsedAt, row.RevokedAt), secret, false);
    }

    public async Task<bool> RevokeTokenAsync(long organizationId, long id, CancellationToken ct)
    {
        var revoked = await repository.RevokeTokenAsync(organizationId, id, ct);
        log.LogInformation("SCIM token {TokenId} revoke for organization {OrganizationId} finished with {Outcome}", id, organizationId,
            revoked ? "revoked" : "not_found");
        return revoked;
    }

    public async Task<ScimUsersResponse> ListAsync(long organizationId, ScimFilter? filter, int? startIndex, int? count, CancellationToken ct)
    {
        var (offset, limit) = ScimRules.Page(startIndex, count, options.MaxPageSize);
        var (total, rows) = await repository.ListUsersAsync(organizationId, filter, offset, limit, ct);
        var resources = rows.Select(row => Map(row)).ToList();
        log.LogInformation("SCIM list in organization {OrganizationId} finished with {Outcome} ({Count} users)", organizationId, "ok", resources.Count);
        return ScimUsersResponse.Create(total, offset + 1, resources.Count, resources);
    }

    public async Task<ScimUserResult> GetAsync(long organizationId, long userId, CancellationToken ct) =>
        await repository.GetUserAsync(organizationId, userId, ct) is { } row
            ? new(Map(row), null)
            : new(null, NotFound());

    public async Task<ScimUserResult> FindAsync(long organizationId, ScimFilter filter, CancellationToken ct) =>
        await repository.FindByFilterAsync(organizationId, filter, ct) is { } row
            ? new(Map(row), null)
            : new(null, null);

    public async Task<ScimUserResult> CreateAsync(long organizationId, long tokenId, JsonElement body, CancellationToken ct)
    {
        if (!ScimRules.TryParseCreate(body, out var input, out var active, out var problem)) return new(null, problem);
        var (outcome, userId) = await repository.CreateUserAsync(organizationId, input.UserName, input.DisplayName, input.ExternalId, active, ct);
        switch (outcome)
        {
            case ScimCreateOutcome.DomainNotAllowed:
                Log(organizationId, tokenId, "create", "domain_not_allowed");
                return new(null, new(StatusCodes.Status400BadRequest, ScimErrors.DomainNotAllowed, ScimRules.InvalidValue));
            case ScimCreateOutcome.Duplicate:
                Log(organizationId, tokenId, "create", "duplicate");
                return new(null, new(StatusCodes.Status409Conflict, ScimErrors.Uniqueness, ScimRules.Uniqueness));
            default:
                Log(organizationId, tokenId, "create", "created");
                await sessions.InvalidateUserAsync(userId);
                return await GetAsync(organizationId, userId, ct);
        }
    }

    public async Task<ScimUserResult> ReplaceAsync(long organizationId, long tokenId, long userId, JsonElement body, CancellationToken ct)
    {
        if (await repository.GetUserAsync(organizationId, userId, ct) is not { } current) return new(null, NotFound());
        if (ScimRules.IsProtected(current.MemberRole))
        {
            Log(organizationId, tokenId, "replace", "protected");
            return new(null, Protected());
        }
        if (!ScimRules.TryParseUserInput(body, out var input, out var problem)) return new(null, problem);
        if (!string.Equals(input.UserName, current.Email, StringComparison.OrdinalIgnoreCase))
        {
            Log(organizationId, tokenId, "replace", "mutability");
            return new(null, new(StatusCodes.Status400BadRequest, ScimErrors.Mutability, ScimRules.Mutability));
        }
        if (!ScimRules.TryParseActive(body, out var active))
            return new(null, new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, ScimRules.InvalidValue));
        var targetActive = active ?? IsActive(current);
        var update = await repository.UpdateProfileAsync(organizationId, userId, true, input.DisplayName, true, input.ExternalId, ct);
        if (update != ScimMutationOutcome.Done) return new(null, ProblemFor(update));
        if (targetActive != IsActive(current) && await repository.SetActiveAsync(organizationId, userId, targetActive, ct) is var changed &&
            changed != ScimMutationOutcome.Done)
            return new(null, ProblemFor(changed));
        if (targetActive != IsActive(current)) await sessions.InvalidateUserAsync(userId);
        Log(organizationId, tokenId, "replace", "updated");
        return await GetAsync(organizationId, userId, ct);
    }

    public async Task<ScimUserResult> PatchAsync(long organizationId, long tokenId, long userId, JsonElement body, CancellationToken ct)
    {
        if (await repository.GetUserAsync(organizationId, userId, ct) is not { } current) return new(null, NotFound());
        if (ScimRules.IsProtected(current.MemberRole))
        {
            Log(organizationId, tokenId, "patch", "protected");
            return new(null, Protected());
        }
        if (!ScimRules.TryParsePatch(body, out var plan, out var problem)) return new(null, problem);
        if (plan.UserNameSet && !string.Equals(plan.UserName, current.Email, StringComparison.OrdinalIgnoreCase))
        {
            Log(organizationId, tokenId, "patch", "mutability");
            return new(null, new(StatusCodes.Status400BadRequest, ScimErrors.Mutability, ScimRules.Mutability));
        }
        var displayNameSet = plan.DisplayNameSet || plan.GivenNameSet || plan.FamilyNameSet;
        string? displayName = null;
        if (displayNameSet)
        {
            displayName = ScimRules.ComposeDisplayName(plan.DisplayName, null, plan.GivenName, plan.FamilyName, current.Email);
            if (displayName.Length > ScimRules.MaxDisplayName)
                return new(null, new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, ScimRules.InvalidValue));
        }
        if (displayNameSet || plan.ExternalIdSet)
        {
            var updated = await repository.UpdateProfileAsync(organizationId, userId, displayNameSet, displayName, plan.ExternalIdSet, plan.ExternalId, ct);
            if (updated != ScimMutationOutcome.Done) return new(null, ProblemFor(updated));
        }
        if (plan.ActiveSet && plan.Active != IsActive(current))
        {
            var changed = await repository.SetActiveAsync(organizationId, userId, plan.Active, ct);
            if (changed != ScimMutationOutcome.Done) return new(null, ProblemFor(changed));
            await sessions.InvalidateUserAsync(userId);
        }
        Log(organizationId, tokenId, "patch", "updated");
        return await GetAsync(organizationId, userId, ct);
    }

    public async Task<ScimProblem?> DeleteAsync(long organizationId, long tokenId, long userId, CancellationToken ct)
    {
        var outcome = await repository.DeleteAsync(organizationId, userId, ct);
        if (outcome == ScimMutationOutcome.Done) await sessions.InvalidateUserAsync(userId);
        Log(organizationId, tokenId, "delete", outcome == ScimMutationOutcome.Done ? "deleted" : OutcomeName(outcome));
        return outcome == ScimMutationOutcome.Done ? null : ProblemFor(outcome);
    }

    ScimUserResource Map(ScimRepository.ScimUserRow row) => ScimMapper.ToResource(row, BaseUrl);

    static bool IsActive(ScimRepository.ScimUserRow row) => row.ScimActive ?? row.MemberRole is not null;

    static bool IsActive(ScimRepository.ScimUserStateRecord row) => row.ScimActive ?? row.MemberRole is not null;

    static ScimProblem NotFound() => new(StatusCodes.Status404NotFound, ScimErrors.UserNotFound);

    static ScimProblem Protected() => new(StatusCodes.Status403Forbidden, ScimErrors.ProtectedUser);

    static ScimProblem ProblemFor(ScimMutationOutcome outcome) =>
        outcome switch
        {
            ScimMutationOutcome.NotFound => NotFound(),
            ScimMutationOutcome.Protected => Protected(),
            _ => new(StatusCodes.Status500InternalServerError, ScimErrors.InvalidValue),
        };

    static string OutcomeName(ScimMutationOutcome outcome) =>
        outcome switch
        {
            ScimMutationOutcome.NotFound => "not_found",
            ScimMutationOutcome.Protected => "protected",
            _ => "done",
        };

    void Log(long organizationId, long tokenId, string operation, string outcome) =>
        log.LogInformation("SCIM {Operation} in organization {OrganizationId} by token {TokenId} finished with {Outcome}", operation, organizationId,
            tokenId, outcome);
}

public readonly record struct ScimTokenRecordResult(ScimRepository.ScimTokenRecord? Token);

public static class ScimMapper
{
    public static ScimUserResource ToResource(ScimRepository.ScimUserRow row, string baseUrl)
    {
        var active = row.ScimActive ?? row.MemberRole is not null;
        var created = row.ScimCreatedAt ?? row.MemberCreatedAt ?? row.UserCreatedAt;
        var updated = row.ScimUpdatedAt ?? row.MemberCreatedAt ?? row.UserCreatedAt;
        return ScimUserResource.Create(row.UserId.ToString(CultureInfo.InvariantCulture), row.ExternalId, row.Email, row.Name, active, created, updated,
            $"{baseUrl}/Users/{row.UserId}");
    }
}
