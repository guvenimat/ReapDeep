using Dapper;
using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Ai;

public static class AiFeatures
{
    public const string ExperimentExplain = "experiment_explain";
    public const string InsightExplain = "insight_explain";
    public const string Query = "query";
    public const string Digest = "digest";

    public static readonly string[] All = [ExperimentExplain, InsightExplain, Query, Digest];

    public static List<string> Validate(List<string>? features)
    {
        var list = (features ?? []).Select(f => f?.Trim() ?? "").Distinct(StringComparer.Ordinal).ToList();
        var unknown = list.Where(f => !All.Contains(f)).ToList();
        Ensure.That(unknown.Count == 0, $"Unknown AI features: {string.Join(", ", unknown)} ({string.Join(" | ", All)})");
        return [.. All.Where(list.Contains)];
    }
}

public sealed record AiAccessState(long OrganizationId, string OrganizationName, bool PlatformEnabled, List<string> PlatformFeatures, bool CustomerEnabled,
    List<string> CustomerFeatures)
{
    public List<string> Effective => PlatformEnabled && CustomerEnabled
        ? [.. AiFeatures.All.Where(f => PlatformFeatures.Contains(f) && CustomerFeatures.Contains(f))]
        : [];

    public List<string> Allowed => PlatformEnabled ? [.. AiFeatures.All.Where(PlatformFeatures.Contains)] : [];
}

public sealed record AiAccessResponse(bool PlatformEnabled, List<string> Allowed, bool Enabled, List<string> Features, List<string> Effective, string? Model);
public sealed record AiAccessBody(bool? Enabled, List<string>? Features);
public sealed record PlatformOrganization(long Id, string Name, int Projects, int Members, bool AiEnabled, List<string> AiFeatures, bool CustomerEnabled,
    List<string> CustomerFeatures, List<string> Effective);
public sealed record PlatformOrganizationsResponse(List<PlatformOrganization> Organizations, string? Model);
