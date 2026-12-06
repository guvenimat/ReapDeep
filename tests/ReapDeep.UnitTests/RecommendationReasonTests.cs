using System.Collections.Frozen;
using ReapDeep.Recommender.Recommendations;

namespace ReapDeep.UnitTests;

public class RecommendationReasonTests
{
    static CatalogItem Item(string id, string category, string? title = null) => new(id, title ?? id.ToUpperInvariant(), category, 10m, "EUR", true, "", "");

    static readonly CatalogSnapshot Snapshot = new(
        new[]
        {
            Item("shirt", "apparel"), Item("tee", "apparel"), Item("chinos", "apparel"), Item("boots", "shoes"),
            Item("sneakers", "shoes"), Item("scarf", "accessories"), Item("belt", "accessories"),
            Item("long", "apparel", new string('x', 300)),
        }.ToFrozenDictionary(i => i.ItemId),
        new Dictionary<string, Candidate[]>
        {
            ["popular"] = [new("boots", 100)], ["trending"] = [new("sneakers", 100)],
        }.ToFrozenDictionary(),
        new Dictionary<string, FrozenDictionary<string, Candidate[]>>
        {
            ["co_viewed"] = new Dictionary<string, Candidate[]> { ["shirt"] = [new("tee", 1)], ["ghost"] = [new("tee", 1)], ["long"] = [new("chinos", 1)] }.ToFrozenDictionary(),
            ["co_viewed_weighted"] = new Dictionary<string, Candidate[]> { ["shirt"] = [new("sneakers", 1)] }.ToFrozenDictionary(),
            ["co_viewed_session"] = new Dictionary<string, Candidate[]> { ["shirt"] = [new("boots", 1)] }.ToFrozenDictionary(),
            ["bought_together"] = new Dictionary<string, Candidate[]> { ["shirt"] = [new("boots", 1)] }.ToFrozenDictionary(),
        }.ToFrozenDictionary());

    static readonly DateTime Now = new(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Global_models_have_fixed_reasons()
    {
        Assert.Equal("Popular in the last 30 days", Snapshot.Recommend("popular", null, null, 1)[0].Reason);
        Assert.Equal("Trending this week", Snapshot.Recommend("trending", null, null, 1)[0].Reason);
    }

    [Theory]
    [InlineData("co_viewed", "Often viewed together with SHIRT")]
    [InlineData("co_viewed_weighted", "Often viewed together with SHIRT")]
    [InlineData("co_viewed_session", "Often viewed together with SHIRT")]
    [InlineData("bought_together", "Often bought together with SHIRT")]
    public void Item_models_name_the_source_item(string model, string expected)
    {
        Assert.Equal(expected, Snapshot.Recommend(model, "shirt", null, 1)[0].Reason);
    }

    [Fact]
    public void A_missing_source_title_uses_the_generic_text()
    {
        Assert.Equal("Often viewed together with this item", Snapshot.Recommend("co_viewed", "ghost", null, 1)[0].Reason);
    }

    [Fact]
    public void Content_fallback_names_the_source_and_category()
    {
        var item = Snapshot.Recommend("co_viewed", "scarf", null, 1, null, true)[0];

        Assert.Equal("belt", item.ItemId);
        Assert.Equal("Similar to SCARF in accessories", item.Reason);
    }

    [Fact]
    public void For_you_never_names_the_history_item_and_popular_fill_keeps_its_reason()
    {
        var history = new[] { new HistoryItem("shirt", 1, new DateTimeOffset(Now).ToUnixTimeSeconds()) };
        var personal = Snapshot.RecommendForPerson(history, null, 1, Now)[0];
        Assert.Equal("Picked for you based on your recent activity", personal.Reason);
        Assert.DoesNotContain("SHIRT", personal.Reason, StringComparison.OrdinalIgnoreCase);

        var popular = Snapshot.RecommendForPerson([], null, 1, Now)[0];
        Assert.Equal("Popular in the last 30 days", popular.Reason);
    }

    [Fact]
    public void A_reason_is_at_most_120_characters()
    {
        Assert.True(Snapshot.Recommend("co_viewed", "long", null, 1)[0].Reason.Length <= 120);
    }
}
