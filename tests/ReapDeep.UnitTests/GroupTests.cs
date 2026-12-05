using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Groups;
using ReapDeep.Analytics.Sql;
using ReapDeep.Ingestion.Capture;
using ReapDeep.Ingestion.Definitions;
using ReapDeep.PersonWorker.Groups;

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

public class GroupPropertyRulesTests
{
    [Fact]
    public void Set_once_only_sets_missing_keys()
    {
        var change = GroupPropertyRules.Apply("""{"plan":"pro"}""", """{"plan":10}""",
            """{"industry":"retail"}""", """{"plan":"free","industry":"software"}""", null, 20);
        var props = JsonNode.Parse(change.PropertiesJson)!;
        Assert.Equal("retail", props["industry"]!.GetValue<string>());
        Assert.Equal("pro", props["plan"]!.GetValue<string>());
        Assert.True(change.Changed);
    }

    [Fact]
    public void Set_overwrites_and_unset_removes()
    {
        var change = GroupPropertyRules.Apply("""{"plan":"pro","industry":"retail"}""", """{"plan":10}""",
            """{"plan":"enterprise"}""", null, """["industry"]""", 20);
        var props = (JsonObject)JsonNode.Parse(change.PropertiesJson)!;
        Assert.Equal("enterprise", props["plan"]!.GetValue<string>());
        Assert.False(props.ContainsKey("industry"));
    }

    [Fact]
    public void An_older_event_cannot_overwrite_a_newer_value()
    {
        var change = GroupPropertyRules.Apply("""{"plan":"pro"}""", """{"plan":20}""",
            """{"plan":"free"}""", null, null, 10);
        var props = JsonNode.Parse(change.PropertiesJson)!;
        Assert.Equal("pro", props["plan"]!.GetValue<string>());
        Assert.False(change.Changed);
    }

    [Fact]
    public void An_older_unset_cannot_remove_a_newer_value()
    {
        var change = GroupPropertyRules.Apply("""{"plan":"pro"}""", """{"plan":20}""",
            null, null, """["plan"]""", 10);
        var props = JsonNode.Parse(change.PropertiesJson)!;
        Assert.Equal("pro", props["plan"]!.GetValue<string>());
        Assert.False(change.Changed);
    }

    [Fact]
    public void Invalid_group_property_names_are_ignored()
    {
        var change = GroupPropertyRules.Apply("{}", "{}", """{"bad/name":"x"}""", null, null, 20);
        Assert.Equal("{}", change.PropertiesJson);
        Assert.False(change.Changed);
    }
}

public class GroupIdentifyEventTests
{
    static byte[] Message(string json) => System.Text.Encoding.UTF8.GetBytes(json);

    [Fact]
    public void Group_identify_parses_type_key_and_changes()
    {
        var e = GroupIdentifyEvent.Parse(Message("""
            {"project_id":1,"event":"$groupidentify","distinct_id":"u","timestamp":"2026-11-06 10:00:00.123456","properties":{"$group_type":"company","$group_key":"acme","$group_set":{"plan":"pro"},"$group_unset":["trial"]}}
            """));
        Assert.NotNull(e);
        Assert.Equal("company", e.GroupType);
        Assert.Equal("acme", e.GroupKey);
        Assert.Equal("""{"plan":"pro"}""", e.Changes.Set);
        Assert.Equal("""["trial"]""", e.Changes.Unset);
    }

    [Theory]
    [InlineData("""{"project_id":1,"event":"$groupidentify","distinct_id":"u","properties":{"$group_type":"Company","$group_key":"acme"}}""")]
    [InlineData("""{"project_id":1,"event":"$groupidentify","distinct_id":"u","properties":{"$group_type":"company"}}""")]
    [InlineData("""{"project_id":1,"event":"$pageview","distinct_id":"u","properties":{"$group_type":"company","$group_key":"acme"}}""")]
    public void Malformed_group_identify_is_rejected(string json) =>
        Assert.Null(GroupIdentifyEvent.Parse(Message(json)));
}

public class GroupSqlTests
{
    [Fact]
    public void Group_sync_upsert_uses_the_group_columns_and_parameters()
    {
        var at = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        var query = GroupSql.Upsert(7, "company", "acme", """{"plan":"pro"}""", at);
        Assert.Contains("INSERT INTO analytics.`groups` (project_id, group_type, group_key, properties, updated_at)", query.Sql);
        Assert.DoesNotContain("acme", query.Sql);
        Assert.Contains(query.Parameters, p => p.Value as string == "acme");
    }

    [Fact]
    public void Group_delete_is_parameterized_and_can_delete_a_type()
    {
        var query = GroupSql.Delete(7, "company", null);
        Assert.Equal("DELETE FROM analytics.`groups` WHERE project_id = @p3 AND group_type = @p4", query.Sql);
        Assert.DoesNotContain("company", query.Sql);
        Assert.Contains(query.Parameters, p => p.Value as string == "company");
    }
}

public class GroupSqlBuilderTests
{
    static readonly DateTime From = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
    static readonly DateTime To = new(2026, 10, 8, 0, 0, 0, DateTimeKind.Utc);
    static SqlBuilder Builder() => new(42, From, To);
    static TimeRange Range() => TimeRange.Parse("2026-10-01", "2026-10-07", TimeZoneInfo.Utc, TimeSpan.FromDays(7));
    static JsonElement Json(string raw) => JsonDocument.Parse(raw).RootElement.Clone();

    [Fact]
    public void Group_filter_joins_groups_once_with_parameterized_type_and_path()
    {
        var b = Builder();
        b.AddFilters([new Filter("group", "plan", "eq", Json("\"pro\""), GroupType: "company")]);
        var sql = b.Select("COUNT(*)");
        Assert.Contains("LEFT JOIN analytics.`groups` g0", sql);
        Assert.Contains("g0.group_type = @p", sql);
        Assert.Contains("get_json_string(e.properties, @p", sql);
        Assert.DoesNotContain("company", sql);
        Assert.Contains(b.Parameters, p => p.Value as string == "company");
        Assert.Contains(b.Parameters, p => p.Value as string == "$.\"$groups\".\"company\"");
    }

    [Fact]
    public void Group_breakdown_uses_the_same_join()
    {
        var plan = TrendSql.Build(Builder, new Series("$pageview", "total"), false, "day", Range(), "UTC",
            new Breakdown("group", "plan", 5, GroupType: "company"));
        var sql = plan.Buckets.Sql;
        Assert.Contains("LEFT JOIN analytics.`groups` g0", sql);
        Assert.Contains("g0.properties", sql);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(sql, "LEFT JOIN analytics.`groups`"));
    }

    [Fact]
    public void Unique_groups_counts_distinct_event_time_group_keys()
    {
        var plan = TrendSql.Build(Builder, new Series("$pageview", "unique_groups", GroupType: "company"), false, "day", Range(), "UTC", null);
        Assert.Contains("COUNT(DISTINCT d.gk)", plan.Buckets.Sql);
        Assert.DoesNotContain("pdi", plan.Buckets.Sql);
        Assert.Contains(plan.Buckets.Parameters, p => p.Value as string == "$.\"$groups\".\"company\"");
    }

    [Fact]
    public void Group_funnel_uses_the_event_time_group_key()
    {
        var query = FunnelSql.Build(Builder(), [new FunnelStep("view", null), new FunnelStep("buy", null)], 3600, null, 1, "company");
        Assert.Contains("window_funnel", query.Sql);
        Assert.Contains("get_json_string(e.properties", query.Sql);
        Assert.Contains("person IS NOT NULL", query.Sql);
        Assert.DoesNotContain("company", query.Sql);
        Assert.Contains(query.Parameters, p => p.Value as string == "$.\"$groups\".\"company\"");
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
