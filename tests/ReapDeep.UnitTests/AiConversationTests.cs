using System.Text.Json;
using System.Text.Json.Nodes;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Ai;
using ReapDeep.QueryApi.Analytics;

namespace ReapDeep.UnitTests;

public class AiConversationTests
{
    static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    static JsonElement Value(string text) => JsonDocument.Parse(JsonSerializer.Serialize(text)).RootElement.Clone();

    static TrendRequest Trend(params Series[] series) => new([.. series], "2026-01-01", "2026-01-08", "day", [], null, false, false);

    [Fact]
    public void History_is_limited_to_five_short_questions()
    {
        Assert.Equal(["first", "second"], AiQueryContextRules.History([" first ", "second"]));

        var tooMany = Assert.Throws<ValidationException>(() => AiQueryContextRules.History(["1", "2", "3", "4", "5", "6"]));
        var empty = Assert.Throws<ValidationException>(() => AiQueryContextRules.History([" "]));
        var longOne = Assert.Throws<ValidationException>(() => AiQueryContextRules.History([new string('x', 501)]));

        Assert.Equal("ai.invalid_context", tooMany.Error.Code);
        Assert.Equal("ai.invalid_context", empty.Error.Code);
        Assert.Equal("ai.invalid_context", longOne.Error.Code);
    }

    [Fact]
    public void A_context_query_must_be_a_small_object()
    {
        var big = Json($$"""{"series":[{"event":"{{new string('x', 9000)}}"}]}""");
        var tooLarge = Assert.Throws<ValidationException>(() => AiQueryContextRules.Query(big));
        var notObject = Assert.Throws<ValidationException>(() => AiQueryContextRules.Query(Json("\"trends\"")));

        Assert.Equal("ai.context_too_large", tooLarge.Error.Code);
        Assert.Equal("ai.invalid_context", notObject.Error.Code);
    }

    [Fact]
    public void A_valid_context_query_passes_the_shared_validation()
    {
        var context = AiQueryContextRules.Query(Json("""{"series":[{"event":"$pageview"}],"date_from":"2026-01-01","date_to":"2026-01-01"}"""));
        var request = JsonSerializer.Deserialize<TrendRequest>(context.GetRawText(), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;

        var plan = QueryValidation.TrendPlan(request, 1, Utc);

        Assert.Equal("day", plan.Interval);
        Assert.Single(plan.Range.Buckets("day"));
    }

    [Fact]
    public void Invalid_output_is_rejected_by_the_same_query_validation()
    {
        var badDate = Assert.Throws<ValidationException>(() => QueryValidation.TrendPlan(
            Trend(new Series("$pageview", "total")) with { DateFrom = "2026-01-09", DateTo = "2026-01-08" }, 1, Utc));
        var badOperator = Assert.Throws<ValidationException>(() => QueryValidation.TrendPlan(
            Trend(new Series("$pageview", "total")) with
            {
                Filters = [new Filter("event", "$browser", "gt", Value("x"))],
            }, 1, Utc));
        var tooManySeries = Assert.Throws<ValidationException>(() => QueryValidation.ValidateTrendSeries(
            [.. Enumerable.Range(0, 11).Select(_ => new Series("$pageview", "total"))]));

        Assert.Equal("query.date_must_before_date", badDate.Error.Code);
        Assert.Equal("query.invalid_filter_op", badOperator.Error.Code);
        Assert.Equal("analysis.series_must_contain_items", tooManySeries.Error.Code);
    }

    [Fact]
    public void Unknown_names_are_reported_for_filters_breakdowns_and_series_properties()
    {
        var query = Json("""
            {"series":[{"event":"$pageview","metric":"sum","property":"missing_property"}],
             "filters":[{"scope":"event","property":"missing_filter","op":"eq","value":"x"}],
             "breakdown":{"scope":"person","property":"missing_person"}}
            """);

        var unknown = AiQueryRules.UnknownNames("trends", query, ["$pageview"], [], ["$browser"], ["plan"]);

        Assert.Equal(["missing_filter", "missing_person", "missing_property"], unknown);
    }

    [Fact]
    public void A_valid_trend_and_funnel_pass_shape_validation()
    {
        QueryValidation.TrendPlan(Trend(new Series("$pageview", "total")), 1, Utc);
        QueryValidation.ValidateFunnel(new FunnelRequest(
            [new FunnelStep("$pageview", null), new FunnelStep("$identify", null)], null, null, null, [], null, null, false), Utc);
    }

    [Fact]
    public void Prompt_lists_only_the_operators_the_sql_builder_supports()
    {
        Assert.Equal("\"eq\" | \"neq\" | \"contains\" | \"not_contains\" | \"in\" | \"is_set\" | \"is_not_set\"", AiEndpoints.FilterOperatorList);
        Assert.DoesNotContain("gt", AiEndpoints.FilterOperatorList);
        Assert.DoesNotContain("not_in", AiEndpoints.FilterOperatorList);
        Assert.Equal(AiEndpoints.FilterOperatorList, string.Join(" | ", SqlBuilder.FilterOps.Select(op => $"\"{op}\"")));
    }

    [Fact]
    public void System_rules_mark_conversation_context_as_data()
    {
        Assert.Contains("context.history", AiGateway.Rules);
        Assert.Contains("context.query", AiGateway.Rules);
    }

    static string FollowUp(string question, string kind, JsonObject query, JsonObject? data = null)
    {
        var payload = new JsonObject
        {
            ["task"] = AiTasks.Query,
            ["question"] = question,
            ["data"] = data ?? new JsonObject
            {
                ["events"] = new JsonArray("$pageview", "$identify"),
                ["event_columns"] = new JsonArray("$device_type", "$browser"),
                ["event_properties"] = new JsonArray(),
                ["person_properties"] = new JsonArray("plan"),
                ["context"] = new JsonObject { ["kind"] = kind, ["query"] = query.DeepClone(), ["history"] = new JsonArray("first question") },
            },
        };
        return payload.ToJsonString();
    }

    static async Task<JsonElement> Fake(string user)
    {
        var text = (await new FakeChatModel().CompleteJsonAsync("", user, CancellationToken.None)).Content;
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    [Fact]
    public async Task The_fake_model_changes_the_interval_and_keeps_the_previous_definition()
    {
        var previous = new JsonObject { ["series"] = new JsonArray(new JsonObject { ["event"] = "$pageview" }), ["date_from"] = "2026-01-01" };
        var reply = await Fake(FollowUp("show it weekly", "trends", previous));

        Assert.Equal("trends", reply.GetProperty("kind").GetString());
        Assert.Equal("week", reply.GetProperty("query").GetProperty("interval").GetString());
        Assert.Equal("2026-01-01", reply.GetProperty("query").GetProperty("date_from").GetString());
    }

    [Fact]
    public async Task The_fake_model_compares_and_breaks_down_by_a_known_property()
    {
        var previous = new JsonObject { ["series"] = new JsonArray(new JsonObject { ["event"] = "$pageview" }) };
        var compare = await Fake(FollowUp("compare with last month", "trends", previous));
        var breakdown = await Fake(FollowUp("break it down by $device_type", "trends", previous));

        Assert.True(compare.GetProperty("query").GetProperty("compare").GetBoolean());
        Assert.Equal("$device_type", breakdown.GetProperty("query").GetProperty("breakdown").GetProperty("property").GetString());
        Assert.Equal("event", breakdown.GetProperty("query").GetProperty("breakdown").GetProperty("scope").GetString());
    }

    [Fact]
    public async Task The_fake_model_switches_a_weekly_funnel_to_a_trend()
    {
        var previous = new JsonObject
        {
            ["steps"] = new JsonArray(new JsonObject { ["event"] = "$pageview" }, new JsonObject { ["event"] = "$identify" }),
            ["date_from"] = "2026-01-01",
            ["filters"] = new JsonArray(),
        };
        var reply = await Fake(FollowUp("show it weekly", "funnels", previous));

        Assert.Equal("trends", reply.GetProperty("kind").GetString());
        Assert.Equal("week", reply.GetProperty("query").GetProperty("interval").GetString());
        Assert.Equal(2, reply.GetProperty("query").GetProperty("series").GetArrayLength());
        Assert.Equal("$identify", reply.GetProperty("query").GetProperty("series")[1].GetProperty("event").GetString());
    }

    [Fact]
    public async Task The_fake_model_leaves_an_unrelated_follow_up_unchanged()
    {
        var previous = new JsonObject { ["series"] = new JsonArray(new JsonObject { ["event"] = "$pageview" }) };
        var reply = await Fake(FollowUp("anything else", "trends", previous));

        Assert.Equal("No change", reply.GetProperty("explanation").GetString());
        Assert.Equal("$pageview", reply.GetProperty("query").GetProperty("series")[0].GetProperty("event").GetString());
    }
}
