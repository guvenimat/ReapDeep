using static ReapDeep.PersonWorker.Recommendations.RecommendationRefreshJob;

namespace ReapDeep.UnitTests;

public class RecommendationCandidateTests
{
    static CandidateRow Row(string source, string itemId) => new(source, itemId, 1);

    static HashSet<string> Catalog(params string[] ids) => new(ids, StringComparer.Ordinal);

    [Fact]
    public void LiveCandidates_drops_items_missing_from_the_catalog_and_keeps_order()
    {
        var rows = new[] { Row("", "a"), Row("", "x"), Row("", "b"), Row("", "y"), Row("", "c") };

        var live = LiveCandidates(rows, Catalog("a", "b", "c"), null);

        Assert.Equal(["a", "b", "c"], live.Select(r => r.ItemId));
    }

    [Fact]
    public void LiveCandidates_applies_the_limit_after_filtering()
    {
        var rows = new[] { Row("", "x"), Row("", "y"), Row("", "a"), Row("", "b"), Row("", "c") };

        var live = LiveCandidates(rows, Catalog("a", "b", "c"), 2);

        Assert.Equal(["a", "b"], live.Select(r => r.ItemId));
    }

    [Fact]
    public void LiveCandidates_without_limit_keeps_all_live_rows_of_every_source()
    {
        var rows = new[] { Row("", "a"), Row("co_viewed", "b"), Row("", "x"), Row("co_viewed", "c") };

        var live = LiveCandidates(rows, Catalog("a", "b", "c"), null);

        Assert.Equal([("", "a"), ("co_viewed", "b"), ("co_viewed", "c")], live.Select(r => (r.Source, r.ItemId)));
    }
}
