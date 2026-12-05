using System.Text.Json;
using ReapDeep.QueryApi.Analytics;

namespace ReapDeep.QueryApi.Groups;

public sealed record GroupTypeRow(string Name, DateTime CreatedAt);
public sealed record GroupTypesResponse(List<GroupTypeRow> GroupTypes);
public sealed record GroupRow(string GroupType, string GroupKey, JsonElement Properties, DateTime UpdatedAt);
public sealed record GroupsResponse(List<GroupRow> Groups, string? NextCursor);
public sealed record GroupDetail(string GroupType, string GroupKey, JsonElement Properties, long MemberCount, List<EventRow> Events);
