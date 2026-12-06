namespace ReapDeep.QueryApi.Auth;

public sealed record LoginRequest(string? Email, string? Password);
public sealed record PasswordChangeRequest(string? CurrentPassword, string? NewPassword);

public sealed record UserInfo(long Id, string Email, string Name);
public sealed record ProjectInfo(long Id, string Name, long OrganizationId, string OrganizationName, string Role, string Timezone, string DataRegion);
public sealed record MeResponse(UserInfo User, List<ProjectInfo> Projects, string CurrentRegion, bool PlatformAdmin = false, string? PlatformRole = null,
    long? SessionOrganizationId = null);
public sealed record ForgotPasswordRequest(string? Email);
public sealed record AuthTokenRequest(string? Token);
public sealed record ResetPasswordRequest(string? Token, string? NewPassword);
public sealed record AuthTokenInfo(string Email, string Purpose);
public sealed record AccountDeletionRequest(string? Password, string? ConfirmEmail, bool? DeleteOrganizations);
public sealed record AccountDeletionResponse(long ApiKeysCreated);
