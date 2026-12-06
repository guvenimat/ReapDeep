using ReapDeep.Analytics.Sql;

namespace ReapDeep.Analytics.Recommendations;

public static class RecommendationReason
{
    public static string For(string source, string? sourceTitle, string? sourceCategory = null, string? itemCategory = null)
    {
        var title = string.IsNullOrWhiteSpace(sourceTitle) ? null : Clip(sourceTitle);
        var reason = source switch
        {
            RecommendationSql.Popular => "Popular in the last 30 days",
            RecommendationSql.Trending => "Trending this week",
            RecommendationSql.CoViewed or RecommendationSql.CoViewedWeighted or RecommendationSql.CoViewedSession =>
                title is null ? "Often viewed together with this item" : $"Often viewed together with {title}",
            RecommendationSql.BoughtTogether =>
                title is null ? "Often bought together with this item" : $"Often bought together with {title}",
            CatalogSnapshotContent => Content(title, sourceCategory, itemCategory),
            RecommendationSql.ForYou => "Picked for you based on your recent activity",
            _ => source,
        };
        return reason.Length <= 120 ? reason : reason[..119] + "…";
    }

    const string CatalogSnapshotContent = "content";

    static string Content(string? title, string? sourceCategory, string? itemCategory)
    {
        var sameCategory = !string.IsNullOrEmpty(sourceCategory) && string.Equals(sourceCategory, itemCategory, StringComparison.OrdinalIgnoreCase);
        var baseText = title is null ? "Similar to this item" : $"Similar to {title}";
        return sameCategory ? $"{baseText} in {Clip(sourceCategory!)}" : baseText;
    }

    static string Clip(string text) => text.Length <= 60 ? text : text[..59] + "…";
}
