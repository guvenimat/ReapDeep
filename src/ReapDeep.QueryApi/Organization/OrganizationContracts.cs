namespace ReapDeep.QueryApi.Organization;

public sealed record AddMemberRequest(string? Email, string? Name, string? Password, string? Role);
public sealed record MemberUpdateRequest(string? Role, bool? AllProjects, List<long>? ProjectIds);
public sealed record MemberRow(long UserId, string Email, string Name, string Role, DateTime CreatedAt, bool Pending, bool AllProjects, List<long> ProjectIds, string? InviteLink = null);
public sealed record MemberLink(string Purpose, string Link, DateTime ExpiresAt);
public sealed record MembersResponse(List<MemberRow> Members);

public sealed record CreateApiKeyRequest(string? Name, string? Scope);
public sealed record ApiKeyRow(long Id, string Name, string Prefix, string Scope, string? CreatedBy, DateTime CreatedAt, DateTime? RevokedAt);
public sealed record ApiKeysResponse(List<ApiKeyRow> ApiKeys);
public sealed record CreatedApiKey(ApiKeyRow ApiKey, string Key);

public sealed record CreateProjectRequest(string? Name, string? Timezone, string? DataRegion);
public sealed record DeleteProjectRequest(string? Confirm);
public sealed record DataRetentionRequest(int? RetentionDays, string? Confirm);
public sealed record ProjectDetail(long Id, string Name, long OrganizationId, string OrganizationName, string Timezone, string PublicKey, DateTime CreatedAt,
    bool AnonymizeIp, bool SensitiveDataScan, int? IngestEventsPerSecond, int RetentionDays, string DataRegion, string? RecommendationSecret = null,
    List<string>? AiFeatures = null, string? AiModel = null, string? IngestUrl = null);
public sealed record ProjectSettingsRequest(bool? AnonymizeIp, bool? SensitiveDataScan);
public sealed record AutocaptureSettings(bool Enabled);
public sealed record AutocaptureSettingsRequest(bool? Enabled);
public sealed record ReplaySettings(bool Enabled, int SampleRate, int RetentionDays);
public sealed record ReplaySettingsRequest(bool? Enabled, int? SampleRate);
public sealed record RecommendationSecretResponse(string RecommendationSecret);
