using ReapDeep.Analytics;
using ReapDeep.Analytics.Groups;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Groups;

public sealed class GroupService(GroupRepository groups, StarRocksClient starRocks)
{
    const int PageSize = 50;
    const int RecentDays = 30;
    const int RecentEvents = 50;

    public async Task<GroupsResponse> ListAsync(ProjectContext project, string? type, string? search, string? cursor, CancellationToken ct)
    {
        var groupType = RequireType(type);
        await groups.EnsureActiveAsync(project.ProjectId, groupType, ct);
        var rows = await groups.ListAsync(project.ProjectId, groupType, string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            cursor, PageSize, ct);
        return new GroupsResponse(rows, rows.Count == PageSize ? rows[^1].GroupKey : null);
    }

    public async Task<GroupDetail?> GetAsync(ProjectContext project, string? type, string? key, CancellationToken ct)
    {
        var groupType = RequireType(type);
        var groupKey = RequireKey(key);
        await groups.EnsureActiveAsync(project.ProjectId, groupType, ct);
        if (await groups.GetAsync(project.ProjectId, groupType, groupKey, ct) is not { } group) return null;

        var now = DateTime.UtcNow;
        var from = now.AddDays(-RecentDays);
        using var gate = StarRocksClient.RequestGate();
        var countTask = starRocks.QueryAsync(GroupSql.MemberCount(new SqlBuilder(project.ProjectId, from, now), groupType, groupKey),
            r => r.GetInt64(0), gate, ct);
        var eventTask = starRocks.QueryAsync(GroupSql.Events(new SqlBuilder(project.ProjectId, from, now), groupType, groupKey, RecentEvents),
            ReadEvent, gate, ct);
        await Task.WhenAll(countTask, eventTask);
        return new GroupDetail(group.GroupType, group.GroupKey, group.Properties, countTask.Result.SingleOrDefault(), eventTask.Result);
    }

    public Task<bool> DeleteAsync(ProjectContext project, string? type, string? key, CancellationToken ct)
    {
        var groupType = RequireType(type);
        var groupKey = RequireKey(key);
        return groups.DeleteGroupAsync(project.ProjectId, groupType, groupKey, ct);
    }

    public async Task<GroupTypesResponse> TypesAsync(ProjectContext project, CancellationToken ct) =>
        new(await groups.ListTypesAsync(project.ProjectId, ct));

    public Task<GroupRepository.TypeChangeResult> DeleteTypeAsync(ProjectContext project, string? type, CancellationToken ct) =>
        groups.DeleteTypeAsync(project.ProjectId, RequireType(type), ct);

    public Task<GroupRepository.TypeChangeResult> RestoreTypeAsync(ProjectContext project, string? type, CancellationToken ct) =>
        groups.RestoreTypeAsync(project.ProjectId, RequireType(type), ct);

    static string RequireType(string? type)
    {
        Ensure.That(!string.IsNullOrWhiteSpace(type), GroupApiErrors.TypeRequired);
        GroupRules.ValidateType(type);
        return type!;
    }

    static string RequireKey(string? key)
    {
        Ensure.That(!string.IsNullOrWhiteSpace(key), GroupApiErrors.KeyRequired);
        GroupRules.ValidateKey(key);
        return key!;
    }

    static EventRow ReadEvent(MySqlConnector.MySqlDataReader r)
    {
        var columns = new Dictionary<string, string>();
        for (var i = 0; i < ColumnMapper.EventColumnList.Length; i++)
            if (!r.IsDBNull(6 + i)) columns[ColumnMapper.EventColumnList[i]] = r.GetString(6 + i);
        return new EventRow(
            r.GetString(0), r.GetString(1), DateTime.SpecifyKind(r.GetDateTime(2), DateTimeKind.Utc), r.GetString(3), r.GetString(4),
            columns, r.IsDBNull(5) ? null : JsonText.Parse(r.GetString(5)));
    }
}
