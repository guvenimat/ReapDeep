namespace ReapDeep.Analytics;

public static class RegionGuard
{
    public static bool IsMisdirected(string? projectRegion, string currentRegion, bool anyRegion = false) =>
        !anyRegion && projectRegion is { Length: > 0 } && !string.Equals(projectRegion, currentRegion, StringComparison.Ordinal);
}
