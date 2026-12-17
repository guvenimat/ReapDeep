using System.Text.Json;
using System.Text.Json.Nodes;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Ai;
using ReapDeep.QueryApi.Analytics;
using ReapDeep.QueryApi.Insights;

namespace ReapDeep.UnitTests;

public class DashboardDraftTests
{
    static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    static TrendRequest Trend(params Series[] series) => new([.. series], null, null, "day", [], null, false, false);

    [Fact]
    public void Unknown_names_for_retention_check_both_events_and_actions()
    {
        var query = Json("""
            {"start_event":"purchase","return_event":"missing_event",
             "filters":[{"scope":"event","property":"missing_property","op":"eq","value":"x"}]}
            """);

        var unknown = AiQueryRules.UnknownNames("retention", query, ["purchase"], [], ["$browser"], ["plan"]);

        Assert.Equal(["missing_event", "missing_property"], unknown);
        Assert.Empty(AiQueryRules.UnknownNames("retention", Json("""{"start_action":"Checkout"}"""), [], ["Checkout"], [], []));
        Assert.Equal(["Nope"], AiQueryRules.UnknownNames("retention", Json("""{"start_action":"Nope"}"""), [], ["Checkout"], [], []));
    }

    [Fact]
    public void An_unknown_kind_is_not_treated_as_a_funnel()
    {
        var unknown = AiQueryRules.UnknownNames("paths", Json("""{"steps":[{"event":"nope"}]}"""), [], [], [], []);

        Assert.Equal(["(unsupported kind)"], unknown);
    }

    [Fact]
    public void A_trend_is_saved_in_the_editor_shape()
    {
        var request = Trend(
            new Series("$pageview", "unique_users"),
            new Series("", "total", Action: "Checkout")) with
        {
            Interval = "week",
            Filters = [new Filter("event", "$browser", "eq", Json("\"Chrome\""))],
            Breakdown = new Breakdown("event", "$device_type", null),
            Compare = true,
        };

        var saved = DashboardDraftRules.TrendSaved(request);

        Assert.Equal("action:Checkout", saved.GetProperty("series")[1].GetProperty("event").GetString());
        Assert.Equal("line", saved.GetProperty("chart").GetString());
        Assert.True(saved.GetProperty("compare").GetBoolean());
        Assert.False(saved.TryGetProperty("date_from", out _));
        Assert.Equal("$device_type", saved.GetProperty("breakdown").GetProperty("property").GetString());

        var back = DashboardDraftRules.TrendRequestFromSaved(saved, "2026-01-01", "2026-01-30");
        Assert.Equal("Checkout", back.Series![1].Action);
        Assert.Equal("2026-01-01", back.DateFrom);
        Assert.Equal("2026-01-30", back.DateTo);
    }

    [Fact]
    public void A_funnel_is_saved_in_the_editor_shape()
    {
        var filter = new Filter("event", "$browser", "eq", Json("\"Chrome\""));
        var request = new FunnelRequest(
            [new FunnelStep("$pageview", null), new FunnelStep("", [filter], "Checkout")],
            null, null, 3600, [], null, 0.5, false);

        var saved = DashboardDraftRules.FunnelSaved(request);

        Assert.Equal("action:Checkout", saved.GetProperty("steps")[1].GetString());
        Assert.Equal("$browser", saved.GetProperty("step_filters")[1][0].GetProperty("property").GetString());
        Assert.Equal(3600, saved.GetProperty("window_seconds").GetInt64());
        Assert.False(saved.TryGetProperty("date_from", out _));

        var back = DashboardDraftRules.FunnelRequestFromSaved(saved, "2026-01-01", "2026-01-30");
        Assert.Equal("Checkout", back.Steps![1].Action);
        Assert.Equal("$browser", back.Steps[1].Filters![0].Property);
    }

    [Fact]
    public void A_retention_request_is_saved_with_the_start_event_as_the_default_return()
    {
        var request = new RetentionRequest("$pageview", null, "day", 14, null, null, [], false);

        var saved = DashboardDraftRules.RetentionSaved(request);

        Assert.Equal("$pageview", saved.GetProperty("start_event").GetString());
        Assert.Equal("$pageview", saved.GetProperty("return_event").GetString());
        Assert.Equal("day", saved.GetProperty("period").GetString());
        Assert.Equal(14, saved.GetProperty("periods").GetInt32());
        Assert.False(saved.TryGetProperty("date_from", out _));

        var back = DashboardDraftRules.RetentionRequestFromSaved(saved, "2026-01-01", "2026-01-30");
        Assert.Equal("$pageview", back.StartEvent);
        Assert.Equal("$pageview", back.ReturnEvent);
    }

    [Fact]
    public void Fewer_than_two_insights_is_the_draft_error()
    {
        var error = Assert.Throws<ValidationException>(() => DashboardDraftRules.EnsureEnough(1)).Error;

        Assert.Equal("ai.invalid_dashboard_draft", error.Code);
        DashboardDraftRules.EnsureEnough(2);
    }

    [Fact]
    public void A_warning_has_a_name_even_when_the_model_omits_one()
    {
        Assert.Equal("(unnamed)", DashboardDraftRules.Warning(null, "name is required").Name);
        Assert.Equal("Daily visitors", DashboardDraftRules.Warning(" Daily visitors ", "reason").Name);
    }

    [Fact]
    public void A_saved_funnel_with_one_step_fails_the_shared_query_validation()
    {
        var saved = Json("""
            {"steps":["$pageview"],"window_seconds":3600,"filters":[],"sampling":1}
            """);
        var request = DashboardDraftRules.FunnelRequestFromSaved(saved, "2026-01-01", "2026-01-30");

        var error = Assert.Throws<ValidationException>(() => QueryValidation.ValidateFunnel(request, TimeZoneInfo.Utc)).Error;

        Assert.Equal("analysis.steps_must_contain_items", error.Code);
    }

    [Fact]
    public void A_saved_trend_without_series_fails_the_shared_query_validation()
    {
        var saved = Json("""{"series":[],"filters":[]}""");
        var request = DashboardDraftRules.TrendRequestFromSaved(saved, "2026-01-01", "2026-01-30");

        var error = Assert.Throws<ValidationException>(() => QueryValidation.ValidateTrendSeries(request.Series!)).Error;

        Assert.Equal("analysis.series_must_contain_items", error.Code);
    }

    [Fact]
    public void The_demo_dashboard_shapes_convert_to_valid_requests()
    {
        var trendSaved = Json("""
            {"series":[{"event":"$pageview","metric":"unique_users"}],"filters":[],"deduplicate":false,"chart":"line"}
            """);
        var funnelSaved = Json("""
            {"steps":["product_viewed","add_to_cart","checkout_started","purchase"],"window_seconds":86400,"filters":[],"sampling":1}
            """);
        var retentionSaved = Json("""
            {"start_event":"$identify","return_event":"$pageview","period":"week","periods":6,"filters":[]}
            """);

        var trend = DashboardDraftRules.TrendRequestFromSaved(trendSaved, "2026-01-01", "2026-01-30");
        var funnel = DashboardDraftRules.FunnelRequestFromSaved(funnelSaved, "2026-01-01", "2026-01-30");
        var retention = DashboardDraftRules.RetentionRequestFromSaved(retentionSaved, "2026-01-01", "2026-01-30");

        QueryValidation.TrendPlan(trend, 1, TimeZoneInfo.Utc);
        QueryValidation.ValidateFunnel(funnel, TimeZoneInfo.Utc);
        Assert.Equal(("$identify", "$pageview", "week", 6), (retention.StartEvent, retention.ReturnEvent, retention.Period, retention.Periods));
    }

    [Fact]
    public async Task The_fake_model_proposes_a_deterministic_dashboard_with_one_invalid_insight()
    {
        var user = new JsonObject
        {
            ["task"] = AiTasks.Dashboard,
            ["question"] = "set up an e-commerce conversion dashboard",
            ["data"] = new JsonObject
            {
                ["events"] = new JsonArray("$pageview", "$identify", "product_viewed", "add_to_cart", "checkout_started", "purchase"),
                ["event_columns"] = new JsonArray("$device_type", "$browser"),
            },
        }.ToJsonString();

        using var doc = JsonDocument.Parse((await new FakeChatModel().CompleteJsonAsync("", user, CancellationToken.None)).Content);
        var root = doc.RootElement;
        var insights = root.GetProperty("insights");

        Assert.StartsWith("AI draft: set up an e-commerce conversion", root.GetProperty("name").GetString());
        Assert.Contains(insights.EnumerateArray(), i => i.GetProperty("name").GetString() == "Daily visitors");
        Assert.Contains(insights.EnumerateArray(), i => i.GetProperty("name").GetString() == "Purchase funnel");
        Assert.Contains(insights.EnumerateArray(), i => i.GetProperty("name").GetString() == "Purchases by device");
        Assert.Contains(insights.EnumerateArray(), i => i.GetProperty("name").GetString() == "Weekly retention");
        Assert.Contains(insights.EnumerateArray(), i =>
            i.GetProperty("query").TryGetProperty("series", out var series)
            && series[0].GetProperty("event").GetString() == "fake_missing_event");
    }
}
