using System.Text.Json;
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
        Ensure.That(unknown.Count == 0, AiErrors.UnknownFeatures(string.Join(", ", unknown), string.Join(" | ", All)));
        return [.. All.Where(list.Contains)];
    }
}

public interface IAiAccessStore
{
    Task<AiAccessState?> ForProjectAsync(long projectId, CancellationToken ct);
    Task<int> CountCallAsync(long projectId, CancellationToken ct);
}

public sealed record AiAccessState(long OrganizationId, string OrganizationName, bool PlatformEnabled, List<string> PlatformFeatures, bool CustomerEnabled,
    List<string> CustomerFeatures, string? Provider = null)
{
    public List<string> Effective => PlatformEnabled && CustomerEnabled
        ? [.. AiFeatures.All.Where(f => PlatformFeatures.Contains(f) && CustomerFeatures.Contains(f))]
        : [];

    public List<string> Allowed => PlatformEnabled ? [.. AiFeatures.All.Where(PlatformFeatures.Contains)] : [];
}

public sealed class AiAccessBody
{
    public bool? Enabled { get; set; }
    public List<string>? Features { get; set; }
    public JsonElement Provider { get; set; }

    public bool TryGetProvider(out string? provider)
    {
        provider = null;
        if (Provider.ValueKind == JsonValueKind.Undefined) return false;
        if (Provider.ValueKind == JsonValueKind.Null) return true;
        Ensure.That(Provider.ValueKind == JsonValueKind.String, AiErrors.UnknownProvider(Provider.GetRawText()));
        provider = Provider.GetString();
        return true;
    }
}

public sealed record AiAccessResponse(bool PlatformEnabled, List<string> Allowed, bool Enabled, List<string> Features, List<string> Effective,
    string? Model, string? Provider, string? ProviderChoice, List<AiProviderInfo> Providers);
public sealed record PlatformOrganization(long Id, string Name, int Projects, int Members, bool AiEnabled, List<string> AiFeatures, bool CustomerEnabled,
    List<string> CustomerFeatures, List<string> Effective, string? Provider);
public sealed record PlatformOrganizationsResponse(List<PlatformOrganization> Organizations, string? Model);
