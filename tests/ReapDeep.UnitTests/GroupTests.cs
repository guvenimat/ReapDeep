using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ReapDeep.Analytics.Groups;
using ReapDeep.Ingestion.Capture;
using ReapDeep.Ingestion.Definitions;

namespace ReapDeep.UnitTests;

public class GroupRulesTests
{
    [Theory]
    [InlineData("company")]
    [InlineData("team")]
    [InlineData("sales_team")]
    public void Group_types_follow_the_lower_snake_case_pattern(string type) =>
        Assert.True(GroupRules.IsValidType(type));

    [Theory]
    [InlineData("Company")]
    [InlineData("1company")]
    [InlineData("company-name")]
    [InlineData("")]
    public void Invalid_group_types_are_rejected(string type) =>
        Assert.False(GroupRules.IsValidType(type));

    [Fact]
    public void Group_keys_are_limited_to_200_utf8_bytes()
    {
        Assert.True(GroupRules.IsValidKey(new string('a', 200)));
        Assert.False(GroupRules.IsValidKey(new string('a', 201)));
        Assert.True(GroupRules.IsValidKey(new string('ğ', 100)));
        Assert.False(GroupRules.IsValidKey(new string('ğ', 101)));
        Assert.False(GroupRules.IsValidKey(""));
    }
}

public class GroupPropertiesTests
{
    static Dictionary<string, JsonElement> Props(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    [Fact]
    public void Valid_groups_are_kept_as_strings()
    {
        var normalized = GroupProperties.Normalize(Props("""{"$groups":{"company":"acme","team":"growth"}}"""))!;
        var groups = normalized["$groups"];
        Assert.Equal("acme", groups.GetProperty("company").GetString());
        Assert.Equal("growth", groups.GetProperty("team").GetString());
    }

    [Fact]
    public void Invalid_entries_are_dropped_without_dropping_the_event()
    {
        var normalized = GroupProperties.Normalize(Props("""
            {"plan":"pro","$groups":{"Company":"acme","team":7,"company":"acme","bad":1}}
            """))!;
        var groups = normalized["$groups"];
        Assert.False(groups.TryGetProperty("Company", out _));
        Assert.False(groups.TryGetProperty("team", out _));
        Assert.False(groups.TryGetProperty("bad", out _));
        Assert.Equal("acme", groups.GetProperty("company").GetString());
        Assert.Equal("pro", normalized["plan"].GetString());
    }

    [Fact]
    public void Non_object_groups_are_removed()
    {
        var normalized = GroupProperties.Normalize(Props("""{"$groups":["company"]}"""))!;
        Assert.False(normalized.ContainsKey("$groups"));
    }

    [Fact]
    public void At_most_five_group_entries_survive()
    {
        var json = """{"$groups":{"a":"1","b":"2","c":"3","d":"4","e":"5","f":"6"}}""";
        var normalized = GroupProperties.Normalize(Props(json))!;
        Assert.Equal(5, normalized["$groups"].EnumerateObject().Count());
    }
}

public class GroupDefinitionTrackerTests
{
    [Fact]
    public void Groups_register_types_and_sightings()
    {
        var tracker = new DefinitionTracker(NullLogger<DefinitionTracker>.Instance);
        tracker.Observe(7, "$pageview", JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            """{"$groups":{"company":"acme"}}"""));
        tracker.Observe(7, "$groupidentify", JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            """{"$group_type":"team","$group_key":"growth","$group_set":{"plan":"pro"}}"""));

        var definitions = tracker.Drain(100);
        Assert.Contains(definitions, d => d.Key.Scope == DefinitionScope.GroupType && d.Key.Name == "company");
        Assert.Contains(definitions, d => d.Key.Scope == DefinitionScope.GroupType && d.Key.Name == "team");
        var groups = tracker.DrainGroups(100);
        Assert.Contains(groups, g => g.GroupType == "company" && g.GroupKey == "acme");
        Assert.Contains(groups, g => g.GroupType == "team" && g.GroupKey == "growth");
    }
}
