using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Cohorts;
using ReapDeep.Analytics.Sql;

namespace ReapDeep.UnitTests;

public class CohortSqlTests
{
    const long Project = 42;
    static readonly DateTime Now = new(2026, 10, 29, 12, 0, 0, DateTimeKind.Utc);

    static JsonElement Json(string raw) => JsonDocument.Parse(raw).RootElement.Clone();

    static CohortCondition Performed(string ev, int count = 1, int days = 30, string op = "gte", List<Filter>? filters = null) =>
        new(ConditionTypes.Performed, Event: ev, CountOp: op, Count: count, WithinDays: days, Filters: filters);

    static CohortCondition NotPerformed(string ev, int days = 30) => new(ConditionTypes.NotPerformed, Event: ev, WithinDays: days);

    static CohortCondition Property(string name, string value) => new(ConditionTypes.PersonProperty, Property: name, Op: "eq", Value: Json($"\"{value}\""));

    static CohortDefinition Def(params CohortCondition[][] groups) =>
        new(groups.Select(g => new CohortGroup(g.ToList())).ToList());

    static object Param(SqlQuery q, string name) => q.Parameters.Single(p => p.Name == name).Value;

    [Fact]
    public void Behavioral_rule_filters_by_project_and_time_and_aggregates_before_the_person_join()
    {
        var q = CohortSql.Count(Project, Def([Performed("product_viewed", 3), NotPerformed("purchase")]), Now);

        Assert.Matches(@"e\.project_id = @p\d+ AND e\.timestamp >= @p\d+ AND e\.timestamp < @p\d+ AND e\.event IN \(@p\d+, @p\d+\) GROUP BY 1, 2", q.Sql);
        Assert.Contains("LEFT JOIN analytics.person_distinct_ids pdi ON a.project_id = pdi.project_id AND a.distinct_id = pdi.distinct_id", q.Sql);
        Assert.Contains("COALESCE(pdi.person_id, a.distinct_id) AS person", q.Sql);
        Assert.DoesNotContain("INNER JOIN", q.Sql);
        Assert.Contains(q.Parameters, p => p.Value is long v && v == Project);
        Assert.Contains(q.Parameters, p => p.Value is DateTime t && t == Now.AddDays(-30));
    }

    [Fact]
    public void An_action_condition_matches_any_of_its_events_and_scans_all_of_them()
    {
        var action = new CohortCondition(ConditionTypes.Performed, Event: "Checkout", CountOp: "gte", Count: 1, WithinDays: 30,
            Action: "Checkout", Events: ["add_to_cart", "begin_checkout"]);
        var q = CohortSql.Count(Project, Def([action, NotPerformed("purchase")]), Now);

        Assert.Contains("SUM(IF(e.event IN (@p", q.Sql);
        Assert.Contains(q.Parameters, p => (p.Value as string) == "begin_checkout");
        Assert.Contains(q.Parameters, p => (p.Value as string) == "add_to_cart");
        Assert.DoesNotContain(q.Parameters, p => (p.Value as string) == "Checkout");
    }

    [Fact]
    public void History_cleanup_uses_a_project_filter_and_a_parameterized_day()
    {
        var q = CohortSql.DeleteHistoryBefore(Project, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Contains("DELETE FROM analytics.cohort_members_history", q.Sql);
        Assert.Contains("project_id = @p", q.Sql);
        Assert.Contains("snapshot_day < CAST(@p", q.Sql);
        Assert.DoesNotContain("2026-01-01", q.Sql);
        Assert.Contains(q.Parameters, p => Equals(p.Value, "2026-01-01"));
    }

    [Fact]
    public void Snapshot_replace_deletes_the_same_project_cohort_and_day_before_inserting()
    {
        var q = CohortSql.DeleteSnapshot(Project, 7, new DateTime(2026, 11, 20, 15, 30, 0, DateTimeKind.Utc));

        Assert.StartsWith("DELETE FROM analytics.cohort_members_history", q.Sql);
        Assert.Contains("project_id = @p", q.Sql);
        Assert.Contains("cohort_id = @p", q.Sql);
        Assert.Contains("snapshot_day = CAST(@p", q.Sql);
        Assert.DoesNotContain("2026-11-20", q.Sql);
        Assert.Contains(q.Parameters, p => p.Value is long v && v == Project);
        Assert.Contains(q.Parameters, p => p.Value is long v && v == 7);
        Assert.Contains(q.Parameters, p => Equals(p.Value, "2026-11-20"));
    }

    [Fact]
    public void Values_are_parameters_not_sql_text()
    {
        var def = Def([Performed("bought'; DROP TABLE x", filters: [new Filter("event", "$browser", "eq", Json("\"Chrome\""))]), Property("plan", "premium-tier")]);
        var q = CohortSql.Count(Project, def, Now);

        Assert.DoesNotContain("DROP TABLE", q.Sql);
        Assert.DoesNotContain("Chrome", q.Sql);
        Assert.DoesNotContain("premium-tier", q.Sql);
        Assert.Contains(q.Parameters, p => (p.Value as string) == "bought'; DROP TABLE x");
        Assert.Contains("e.browser = @p", q.Sql);
    }

    [Fact]
    public void Count_operators_and_negation_become_per_person_conditions()
    {
        var q = CohortSql.Count(Project, Def([Performed("a", 3), Performed("b", 2, op: "lte"), Performed("c", 5, op: "eq"), NotPerformed("d")]), Now);

        Assert.Matches(@"x\.c0 >= @p\d+", q.Sql);
        Assert.Matches(@"x\.c1 BETWEEN 1 AND @p\d+", q.Sql);
        Assert.Matches(@"x\.c2 = @p\d+", q.Sql);
        Assert.Contains("x.c3 = 0", q.Sql);
    }

    [Fact]
    public void Property_only_group_reads_persons_without_scanning_events()
    {
        var q = CohortSql.Count(Project, Def([Property("plan", "pro")]), Now);

        Assert.DoesNotContain("analytics.events", q.Sql);
        Assert.Contains("FROM analytics.persons p WHERE p.project_id = @p", q.Sql);
        Assert.Contains("p.is_deleted = 0", q.Sql);
        Assert.Contains("get_json_string(p.properties, @p", q.Sql);
    }

    [Fact]
    public void Property_with_negation_keeps_persons_who_never_did_the_event()
    {
        var q = CohortSql.Count(Project, Def([Property("plan", "pro"), NotPerformed("purchase", 14)]), Now);

        Assert.Contains("FROM analytics.persons p LEFT JOIN (", q.Sql);
        Assert.Contains("COALESCE(x.c0, 0) = 0", q.Sql);
    }

    [Fact]
    public void Groups_are_combined_with_union()
    {
        var q = CohortSql.Count(Project, Def([Performed("a")], [Property("plan", "pro")]), Now);

        Assert.Equal(1, q.Sql.Split(" UNION ").Length - 1);
        Assert.StartsWith("WITH members AS (", q.Sql);
    }

    [Fact]
    public void Materialize_expands_persons_to_every_distinct_id_and_keeps_anonymous_members()
    {
        var q = CohortSql.Materialize(Project, 7, 1234, Def([Performed("a")]), Now);

        Assert.StartsWith("INSERT INTO analytics.cohort_members (project_id, cohort_id, version, distinct_id) WITH members AS (", q.Sql);
        Assert.Contains("FROM members m JOIN analytics.person_distinct_ids pdi ON pdi.project_id = @p", q.Sql);
        Assert.Contains("UNION ALL SELECT", q.Sql);
        Assert.Contains("FROM members m LEFT ANTI JOIN analytics.person_distinct_ids pdi", q.Sql);
        Assert.Contains(q.Parameters, p => p.Value is long v && v == 1234);
    }

    [Fact]
    public void Person_count_matches_the_person_expression_of_the_analyses()
    {
        var q = CohortSql.PersonCount(Project, 7, 1234);

        Assert.StartsWith("SELECT COUNT(DISTINCT COALESCE(pdi.person_id, cm.distinct_id))", q.Sql);
        Assert.Contains("LEFT JOIN analytics.person_distinct_ids pdi ON cm.project_id = pdi.project_id AND cm.distinct_id = pdi.distinct_id", q.Sql);
        Assert.Matches(@"cm\.project_id = @p\d+ AND cm\.cohort_id = @p\d+ AND cm\.version = @p\d+", q.Sql);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(91)]
    public void Window_outside_1_to_90_days_is_rejected(int days)
    {
        Assert.Throws<ValidationException>(() => CohortRules.Normalize(Def([Performed("a", days: days)])));
    }

    static CohortCondition Funnel(string outcome, int step, params string[] steps) =>
        new(ConditionTypes.Funnel, WithinDays: 30, Steps: steps.ToList(), Step: step, Outcome: outcome, WindowSeconds: 3600);

    static CohortCondition FunnelWithFilters(string outcome, int step, string[] steps, List<List<Filter>>? filters) =>
        new(ConditionTypes.Funnel, WithinDays: 30, Steps: steps.ToList(), Step: step, Outcome: outcome, WindowSeconds: 3600, StepFilters: filters);

    [Fact]
    public void Funnel_condition_applies_step_filters_inside_window_funnel()
    {
        var filter = new Filter("event", "source", "eq", Json("\"banner\""));
        var q = CohortSql.Count(Project, Def([FunnelWithFilters("converted", 2, ["view", "buy"], [[], [filter]])]), Now);

        Assert.Matches(@"window_funnel\(3600, e\.timestamp, 0, \[e\.event = @p\d+, \(e\.event = @p\d+ AND get_json_string\(e\.properties, @p\d+\) = @p\d+\)\]", q.Sql);
        Assert.DoesNotContain("banner", q.Sql);
        Assert.Contains(q.Parameters, p => (p.Value as string) == "banner");
        Assert.Contains(q.Parameters, p => (p.Value as string) == "$.\"source\"");
    }

    [Fact]
    public void Funnel_condition_without_step_filters_keeps_the_same_sql()
    {
        var noFilters = CohortSql.Count(Project, Def([Funnel("dropped", 1, "view", "buy")]), Now);
        var nullFilters = CohortSql.Count(Project, Def([FunnelWithFilters("dropped", 1, ["view", "buy"], null)]), Now);
        var emptyFilters = CohortSql.Count(Project, Def([FunnelWithFilters("dropped", 1, ["view", "buy"], [[], []])]), Now);

        Assert.Equal(noFilters.Sql, nullFilters.Sql);
        Assert.Equal(noFilters.Sql, emptyFilters.Sql);
        Assert.Equal(noFilters.Parameters, nullFilters.Parameters);
        Assert.Equal(noFilters.Parameters, emptyFilters.Parameters);
        Assert.Contains("window_funnel(3600, e.timestamp, 0, [e.event = @p", noFilters.Sql);
    }

    [Fact]
    public void Funnel_step_filters_must_match_the_steps_and_be_event_scope()
    {
        var wrongLength = FunnelWithFilters("dropped", 1, ["view", "buy"], [[new Filter("event", "source", "eq", Json("\"banner\""))]]);
        Assert.Throws<ValidationException>(() => CohortRules.Normalize(Def([wrongLength])));

        var personScope = FunnelWithFilters("dropped", 1, ["view", "buy"], [[], [new Filter("person", "plan", "eq", Json("\"pro\""))]]);
        Assert.Throws<ValidationException>(() => CohortRules.Normalize(Def([personScope])));

        var tooMany = FunnelWithFilters("dropped", 1, ["view", "buy"], [[], Enumerable.Range(0, 6).Select(_ => new Filter("event", "source", "eq", Json("\"banner\""))).ToList()]);
        Assert.Throws<ValidationException>(() => CohortRules.Normalize(Def([tooMany])));
    }

    [Fact]
    public void Funnel_step_filters_round_trip_through_snake_case_json()
    {
        var json = """{"groups":[{"conditions":[{"type":"funnel","within_days":30,"steps":["view","buy"],"step":2,"outcome":"converted","window_seconds":3600,"step_filters":[[],[{"scope":"event","property":"source","op":"eq","value":"banner"}]]}]}]}""";
        var def = JsonSerializer.Deserialize(json, CohortJsonContext.Default.CohortDefinition)!;
        var c = def.Groups![0].Conditions![0];

        Assert.Equal(json, JsonSerializer.Serialize(def, CohortJsonContext.Default.CohortDefinition));
        Assert.Equal("source", c.StepFilters![1][0].Property);
        Assert.Equal("banner", c.StepFilters[1][0].Value!.Value.GetString());
    }

    [Fact]
    public void Funnel_condition_selects_persons_by_their_furthest_step()
    {
        var dropped = CohortSql.Count(Project, Def([Funnel("dropped", 2, "view", "cart", "buy")]), Now);
        Assert.Contains("window_funnel(3600, e.timestamp, 0, [", dropped.Sql);
        Assert.Contains("f.lvl = 2", dropped.Sql);
        Assert.Contains("e.project_id = @p", dropped.Sql);
        Assert.Contains("LEFT JOIN analytics.person_distinct_ids pdi", dropped.Sql);
        Assert.DoesNotContain("INNER JOIN", dropped.Sql);
        Assert.DoesNotContain("'view'", dropped.Sql);
        Assert.Contains(dropped.Parameters, x => x.Value is DateTime d && d == Now.AddDays(-30));

        var converted = CohortSql.Count(Project, Def([Funnel("converted", 3, "view", "cart", "buy")]), Now);
        Assert.Contains("f.lvl >= 3", converted.Sql);
    }

    [Fact]
    public void Funnel_condition_combines_with_other_conditions_in_its_group()
    {
        var q = CohortSql.Count(Project, Def([Funnel("dropped", 1, "view", "buy"), NotPerformed("support_ticket"), Property("plan", "pro")]), Now);
        Assert.Contains("window_funnel", q.Sql);
        Assert.Contains("COALESCE(x.c0, 0) = 0", q.Sql);
        Assert.Contains("JOIN analytics.persons p", q.Sql);
    }

    [Theory]
    [InlineData("dropped", 3)]
    [InlineData("dropped", 0)]
    [InlineData("converted", 1)]
    [InlineData("converted", 4)]
    [InlineData("left", 1)]
    public void Funnel_condition_rejects_steps_outside_the_funnel(string outcome, int step) =>
        Assert.Throws<ValidationException>(() => CohortRules.Normalize(Def([Funnel(outcome, step, "view", "cart", "buy")])));

    [Fact]
    public void Funnel_condition_needs_two_to_eight_steps_and_a_sane_window()
    {
        Assert.Throws<ValidationException>(() => CohortRules.Normalize(Def([Funnel("dropped", 1, "view")])));
        Assert.Throws<ValidationException>(() => CohortRules.Normalize(Def([Funnel("dropped", 1, Enumerable.Range(0, 9).Select(i => $"e{i}").ToArray())])));
        var tooLong = Funnel("dropped", 1, "view", "buy") with { WindowSeconds = 91L * 86400 };
        Assert.Throws<ValidationException>(() => CohortRules.Normalize(Def([tooLong])));
        var defaults = CohortRules.Normalize(Def([new CohortCondition(ConditionTypes.Funnel, WithinDays: 7, Steps: ["view", "buy"])]));
        var c = defaults.Groups![0].Conditions![0];
        Assert.Equal(("dropped", 1, 86400L), (c.Outcome, c.Step, c.WindowSeconds));
    }

    [Fact]
    public void Group_with_only_negative_conditions_is_rejected()
    {
        var ex = Assert.Throws<ValidationException>(() => CohortRules.Normalize(Def([NotPerformed("purchase")])));
        Assert.Contains("not_performed_event alone", ex.Message);
    }

    [Fact]
    public void Person_filters_inside_a_behavioral_condition_are_rejected()
    {
        var def = Def([Performed("a", filters: [new Filter("person", "plan", "eq", Json("\"pro\""))])]);
        Assert.Throws<ValidationException>(() => CohortRules.Normalize(def));
    }

    [Fact]
    public void Too_many_groups_or_conditions_are_rejected()
    {
        Assert.Throws<ValidationException>(() => CohortRules.Normalize(Def([.. Enumerable.Range(0, 6).Select(_ => new[] { Performed("a") })])));
        Assert.Throws<ValidationException>(() => CohortRules.Normalize(Def([.. Enumerable.Range(0, 11).Select(_ => Performed("a"))])));
    }

    [Fact]
    public void Definition_round_trips_through_snake_case_json()
    {
        var json = """{"groups":[{"conditions":[{"type":"performed_event","event":"a","count_op":"gte","count":3,"within_days":30}]}]}""";
        var def = JsonSerializer.Deserialize(json, CohortJsonContext.Default.CohortDefinition)!;
        var c = def.Groups![0].Conditions![0];

        Assert.Equal(("gte", 3, 30), (c.CountOp, c.Count, c.WithinDays));
        Assert.Equal(json, JsonSerializer.Serialize(def, CohortJsonContext.Default.CohortDefinition));
    }

    static readonly IReadOnlyDictionary<long, CohortRef> Cohorts = new Dictionary<long, CohortRef> { [7] = new(7, "Buyers", 1234) };

    [Fact]
    public void Cohort_filter_is_a_colocated_semi_join_on_the_events_table()
    {
        var b = new SqlBuilder(Project, Now.AddDays(-7), Now);
        b.AddFilters([new Filter("cohort", "7", "in", null)], Cohorts);
        var q = b.Build(b.Select("COUNT(*)"));

        Assert.Matches(@"FROM analytics\.events e LEFT SEMI JOIN analytics\.cohort_members cm0 ON cm0\.project_id = e\.project_id AND cm0\.distinct_id = e\.distinct_id AND cm0\.cohort_id = @p\d+ AND cm0\.version = @p\d+ WHERE e\.project_id = @p0", q.Sql);
        Assert.Contains(q.Parameters, p => p.Value is long v && v == 1234);
    }

    [Fact]
    public void Excluding_a_cohort_is_an_anti_join()
    {
        var b = new SqlBuilder(Project, Now.AddDays(-7), Now);
        b.AddFilters([new Filter("cohort", "7", "not_in", null)], Cohorts);

        Assert.Contains("LEFT ANTI JOIN analytics.cohort_members cm0", b.Select("COUNT(*)"));
    }

    [Fact]
    public void Cohort_filter_joins_after_the_unique_users_pre_aggregation()
    {
        var plan = TrendSql.Build(() =>
        {
            var b = new SqlBuilder(Project, Now.AddDays(-7), Now);
            b.AddFilters([new Filter("cohort", "7", "in", null)], Cohorts);
            return b;
        }, new Series("$pageview", "unique_users"), false, "day", TimeRange.Parse("2026-10-20", "2026-10-26", TimeZoneInfo.Utc, TimeSpan.FromDays(7)), "UTC", null);

        Assert.Matches(@"FROM \(SELECT a\.\* FROM \(SELECT e\.project_id, e\.distinct_id, .* FROM analytics\.events e WHERE .* GROUP BY 1, 2, 3\) a LEFT SEMI JOIN analytics\.cohort_members cm0 ON cm0\.project_id = a\.project_id AND cm0\.distinct_id = a\.distinct_id .*\) d LEFT JOIN analytics\.person_distinct_ids pdi", plan.Buckets.Sql);
    }

    [Fact]
    public void Unknown_cohort_or_invalid_operator_is_rejected()
    {
        var b = new SqlBuilder(Project, Now.AddDays(-7), Now);
        Assert.Throws<ValidationException>(() => b.AddFilters([new Filter("cohort", "99", "in", null)], Cohorts));
        Assert.Throws<ValidationException>(() => b.AddFilters([new Filter("cohort", "7", "eq", null)], Cohorts));
        Assert.Throws<ValidationException>(() => b.AddFilters([new Filter("cohort", "abc", "in", null)], Cohorts));
    }
}
