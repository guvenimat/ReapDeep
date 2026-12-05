using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Analytics;

namespace ReapDeep.UnitTests;

public class HeatmapRulesTests
{
    static readonly JsonElement Value = JsonDocument.Parse("\"x\"").RootElement.Clone();

    [Fact]
    public void Event_defaults_to_autocapture()
    {
        Assert.Equal("$autocapture", HeatmapRules.Event(null));
        Assert.Equal("$rageclick", HeatmapRules.Event("$rageclick"));
        Assert.Throws<ValidationException>(() => HeatmapRules.Event("click"));
    }

    [Fact]
    public void Viewport_accepts_only_known_values()
    {
        Assert.Equal("all", HeatmapRules.Viewport(null));
        Assert.Equal("desktop", HeatmapRules.Viewport("desktop"));
        Assert.Throws<ValidationException>(() => HeatmapRules.Viewport("wide"));
    }

    [Fact]
    public void Pathname_is_optional_but_must_start_with_a_slash_and_fit()
    {
        Assert.Null(HeatmapRules.Pathname(null));
        Assert.Null(HeatmapRules.Pathname(" "));
        Assert.Equal("/pricing", HeatmapRules.Pathname(" /pricing "));
        Assert.Throws<ValidationException>(() => HeatmapRules.Pathname("pricing"));
        Assert.Throws<ValidationException>(() => HeatmapRules.Pathname("/" + new string('x', 1000)));
    }

    [Theory]
    [InlineData("person")]
    [InlineData("cohort")]
    [InlineData("group")]
    public void Only_event_filters_are_allowed(string scope)
    {
        var filter = new Filter(scope, "x", "eq", Value);
        Assert.Throws<ValidationException>(() => HeatmapRules.EnsureEventFilters([filter]));
    }

    [Fact]
    public void Event_filters_pass()
    {
        HeatmapRules.EnsureEventFilters([new Filter(null, "$el_tag", "eq", Value), new Filter("event", "$el_text", "eq", Value)]);
    }
}
