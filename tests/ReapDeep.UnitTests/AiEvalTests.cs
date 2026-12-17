using System.Text.Json;
using System.Text.Json.Nodes;
using ReapDeep.AiEval;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Ai;
using ReapDeep.QueryApi.Analytics;

namespace ReapDeep.UnitTests;

public class AiEvalTests
{
    static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    static EvalCase Case(EvalExpectation expected, string id = "case") => new(id, "question", null, expected);

    [Fact]
    public void Query_eval_scorer_passes_a_matching_trend_answer()
    {
        var result = QueryEvalScorer.Score(
            Case(new EvalExpectation(Kind: "trends", Events: ["$pageview"], Interval: "day", Metric: "total")),
            Json("""{"kind":"trends","query":{"series":[{"event":"$pageview","metric":"total"}],"interval":"day"}}"""));

        Assert.True(result.Passed);
        Assert.Equal(["kind", "events", "interval", "metric"], result.Fields.Select(f => f.Field));
        Assert.All(result.Fields, f => Assert.True(f.Passed));
    }

    [Fact]
    public void Query_eval_scorer_treats_trend_events_as_a_set()
    {
        var result = QueryEvalScorer.Score(
            Case(new EvalExpectation(Kind: "trends", Events: ["$pageview", "purchase"])),
            Json("""{"kind":"trends","query":{"series":[{"event":"purchase","metric":"total"},{"event":"$pageview","metric":"total"}]}}"""));

        Assert.True(result.Passed);
    }

    [Fact]
    public void Query_eval_scorer_requires_funnel_event_order()
    {
        var expected = Case(new EvalExpectation(Kind: "funnels", Events: ["product_viewed", "purchase"]));
        var wrong = QueryEvalScorer.Score(expected,
            Json("""{"kind":"funnels","query":{"steps":[{"event":"purchase"},{"event":"product_viewed"}]}}"""));
        var right = QueryEvalScorer.Score(expected,
            Json("""{"kind":"funnels","query":{"steps":[{"event":"product_viewed"},{"event":"purchase"}]}}"""));

        Assert.False(wrong.Passed);
        Assert.True(right.Passed);
    }

    [Fact]
    public void Query_eval_scorer_ignores_fields_not_in_expected()
    {
        var result = QueryEvalScorer.Score(
            Case(new EvalExpectation(Kind: "trends", Events: ["$pageview"])),
            Json("""{"kind":"trends","query":{"series":[{"event":"$pageview","metric":"total"}],"interval":"week","compare":true,"breakdown":{"scope":"event","property":"country"}}}"""));

        Assert.True(result.Passed);
        Assert.Equal(["kind", "events"], result.Fields.Select(f => f.Field));
    }

    [Fact]
    public void Query_eval_scorer_scores_breakdown_filters_compare_metric_and_date_range()
    {
        var expected = new EvalExpectation(Kind: "trends", Events: ["purchase"], Breakdown: new EvalBreakdown("event", "country"),
            Filters: [new EvalFilter("event", "$device_type", "eq", JsonSerializer.SerializeToElement("Mobile"))], Compare: true, Metric: "unique_users",
            DateRangeDays: 7);
        var result = QueryEvalScorer.Score(Case(expected),
            Json("""
                {"kind":"trends","query":{"series":[{"event":"purchase","metric":"unique_users"}],"compare":true,
                 "breakdown":{"scope":"event","property":"country"},"filters":[{"scope":"event","property":"$device_type","op":"eq","value":"Mobile"}],
                 "date_from":"2026-12-01","date_to":"2026-12-07"}}
                """));

        Assert.True(result.Passed);
        Assert.Contains(result.Fields, f => f.Field == "breakdown" && f.Passed);
        Assert.Contains(result.Fields, f => f.Field == "filters" && f.Passed);
        Assert.Contains(result.Fields, f => f.Field == "compare" && f.Passed);
        Assert.Contains(result.Fields, f => f.Field == "metric" && f.Passed);
        Assert.Contains(result.Fields, f => f.Field == "date_range_days" && f.Passed);
    }

    [Fact]
    public void Query_eval_scorer_passes_a_negative_case_only_with_status_422()
    {
        var expected = Case(new EvalExpectation(HttpStatus: 422), "negative");
        var pass = QueryEvalScorer.Score(expected, Json("""{"http_status":422,"body":{"error":"unknown"}}"""));
        var fail = QueryEvalScorer.Score(expected, Json("""{"http_status":200,"kind":"trends","query":{}}"""));

        Assert.True(pass.Passed);
        Assert.False(fail.Passed);
        Assert.Equal("http_status", Assert.Single(pass.Fields).Field);
    }

    static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ReapDeep.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }

    static IReadOnlyList<EvalCase> Dataset() => EvalDataset.Load(Path.Combine(Root(), "tools", "ReapDeep.AiEval", "query-eval.json"));

    [Fact]
    public void Query_eval_dataset_has_thirty_unique_cases_with_mixed_languages_and_contexts()
    {
        var cases = Dataset();

        Assert.Equal(30, cases.Count);
        Assert.Equal(30, cases.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(5, cases.Count(c => c.Context is { ValueKind: JsonValueKind.Object }));
        Assert.Equal(3, cases.Count(c => c.Expected.HttpStatus == 422));
        Assert.Equal(20, cases.Count(c => c.Id.StartsWith("en-", StringComparison.Ordinal)));
        Assert.Equal(10, cases.Count(c => c.Id.StartsWith("tr-", StringComparison.Ordinal)));
    }

    [Fact]
    public void Every_expected_query_in_the_eval_dataset_passes_shared_query_validation_against_the_fixed_schema()
    {
        var events = new[] { "$pageview", "product_viewed", "add_to_cart", "checkout_started", "purchase", "signup" };
        var properties = new[] { "$device_type", "$browser", "country", "category", "price", "plan" };
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        var cases = Dataset();

        foreach (var evalCase in cases.Where(c => c.Expected.HttpStatus is null))
        {
            var expected = evalCase.Expected;
            Assert.True(expected.Kind is "trends" or "funnels", evalCase.Id);
            Assert.NotNull(expected.Events);
            Assert.NotEmpty(expected.Events);
            var to = new DateOnly(2026, 12, 7);
            var from = to.AddDays(-((expected.DateRangeDays ?? 7) - 1));
            var query = new JsonObject
            {
                ["date_from"] = from.ToString("yyyy-MM-dd"),
                ["date_to"] = to.ToString("yyyy-MM-dd"),
            };
            if (expected.Interval is not null) query["interval"] = expected.Interval;
            if (expected.Compare is not null) query["compare"] = expected.Compare.Value;
            if (expected.Filters is not null)
                query["filters"] = new JsonArray(expected.Filters.Select(f => (JsonNode?)new JsonObject
                {
                    ["scope"] = f.Scope ?? "event",
                    ["property"] = f.Property,
                    ["op"] = f.Operator,
                    ["value"] = f.Value is { } value ? JsonNode.Parse(value.GetRawText()) : null,
                }).ToArray());
            if (expected.Breakdown is not null)
                query["breakdown"] = new JsonObject { ["scope"] = expected.Breakdown.Scope ?? "event", ["property"] = expected.Breakdown.Property };
            if (expected.Kind == "trends")
            {
                var metric = expected.Metric ?? "total";
                query["series"] = new JsonArray(expected.Events.Select(e =>
                {
                    var series = new JsonObject { ["event"] = e, ["metric"] = metric };
                    if (metric is "sum" or "avg" or "median" or "p90" or "min" or "max") series["property"] = "price";
                    return (JsonNode?)series;
                }).ToArray());
                var request = JsonSerializer.Deserialize<TrendRequest>(query.ToJsonString(), options) ?? throw new InvalidOperationException(evalCase.Id);
                QueryValidation.ValidateTrendSeries(request.Series!);
                QueryValidation.TrendPlan(request, request.Series!.Count, TimeZoneInfo.Utc);
            }
            else
            {
                query["steps"] = new JsonArray(expected.Events.Select(e => (JsonNode?)new JsonObject { ["event"] = e }).ToArray());
                var request = JsonSerializer.Deserialize<FunnelRequest>(query.ToJsonString(), options) ?? throw new InvalidOperationException(evalCase.Id);
                QueryValidation.ValidateFunnel(request, TimeZoneInfo.Utc);
            }
            var unknown = AiQueryRules.UnknownNames(expected.Kind, JsonSerializer.SerializeToElement(query), events, [], properties, []);
            Assert.Empty(unknown);
        }
    }
}
