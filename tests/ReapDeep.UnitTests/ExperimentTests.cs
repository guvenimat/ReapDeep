using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Experiments;
using ReapDeep.Analytics.Flags;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Experiments;

namespace ReapDeep.UnitTests;

public class DistributionTests
{
    static void Close(double expected, double actual, double relative = 1e-10)
    {
        var tolerance = Math.Max(Math.Abs(expected) * relative, 1e-300);
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"expected {expected:R}, got {actual:R}");
    }

    [Theory]
    [InlineData(0.0, 0.5)]
    [InlineData(0.5, 0.6914624612740131)]
    [InlineData(1.0, 0.8413447460685429)]
    [InlineData(1.959963984540054, 0.975)]
    [InlineData(2.5, 0.9937903346742238)]
    [InlineData(-1.3, 0.09680048458561036)]
    [InlineData(3.5, 0.9997673709209645)]
    [InlineData(6.0, 0.9999999990134123)]
    [InlineData(-8.0, 6.22096057427174e-16)]
    public void Normal_cdf_matches_scipy(double z, double expected) => Close(expected, Distributions.NormalCdf(z), 1e-9);

    [Theory]
    [InlineData(0.1, 0.8875370839817152)]
    [InlineData(1.0, 0.15729920705028516)]
    [InlineData(2.0, 0.004677734981047266)]
    [InlineData(4.0, 1.541725790028002e-08)]
    [InlineData(6.0, 2.1519736712498913e-17)]
    public void Erfc_matches_scipy_also_in_the_far_tail(double x, double expected) => Close(expected, Distributions.Erfc(x), 1e-9);

    [Theory]
    [InlineData(2.0, 5, 0.9490302605850709)]
    [InlineData(-1.5, 10, 0.08225366322272008)]
    [InlineData(0.7, 3.5, 0.7361829288271604)]
    [InlineData(3.0, 100.25, 0.9982969788937842)]
    [InlineData(2.2, 1, 0.8642002512199082)]
    [InlineData(5.0, 2000, 0.9999996883551082)]
    public void Student_t_cdf_matches_scipy(double t, double df, double expected) => Close(expected, Distributions.StudentTCdf(t, df), 1e-9);

    [Theory]
    [InlineData(1, 12.706204736432095)]
    [InlineData(2, 4.302652729696142)]
    [InlineData(5, 2.570581835636314)]
    [InlineData(10, 2.2281388519649385)]
    [InlineData(30, 2.0422724563012373)]
    [InlineData(57.3, 2.002238268231336)]
    [InlineData(1000, 1.9623390808264074)]
    [InlineData(100000, 1.9599877075346093)]
    public void Student_t_97_5_percent_quantile_matches_scipy(double df, double expected) => Close(expected, Distributions.StudentTQuantile975(df), 1e-9);

    [Theory]
    [InlineData(1.0, 1, 0.31731050786291115)]
    [InlineData(3.84, 1, 0.05004352124870519)]
    [InlineData(5.99, 2, 0.05003662708658629)]
    [InlineData(20.0, 1, 7.744216431044088e-06)]
    [InlineData(10.0, 4, 0.04042768199451279)]
    [InlineData(0.5, 3, 0.9188914116546758)]
    [InlineData(50.0, 9, 1.0772382022574693e-07)]
    public void Chi_square_survival_matches_scipy(double x, double df, double expected) => Close(expected, Distributions.ChiSquareSurvival(x, df), 1e-9);

    [Theory]
    [InlineData(0.5, 0.5723649429247)]
    [InlineData(1, 0.0)]
    [InlineData(4.5, 2.4537365708424423)]
    [InlineData(10, 12.801827480081469)]
    [InlineData(100.5, 361.43554046777757)]
    public void Log_gamma_matches_scipy(double x, double expected) => Assert.Equal(expected, Distributions.LogGamma(x), 1e-12);

    [Theory]
    [InlineData(0.3, 2, 3, 0.34829999999999994)]
    [InlineData(0.9, 0.5, 12.5, 0.9999999999999476)]
    [InlineData(0.05, 30, 0.5, 9.793216739467787e-41)]
    public void Regularized_beta_matches_scipy(double x, double a, double b, double expected) => Close(expected, Distributions.RegularizedBeta(x, a, b), 1e-9);
}

public class ExperimentStatsTests
{
    static void Close(double expected, double? actual, double relative = 1e-9)
    {
        Assert.NotNull(actual);
        Assert.True(Math.Abs(expected - actual.Value) <= Math.Abs(expected) * relative + 1e-15, $"expected {expected:R}, got {actual:R}");
    }

    [Theory]
    [InlineData(200, 40, 200, 60, 2.3094010767585025, 0.020921335337794035, 0.01569876146648773, 0.1843012385335122, 0.5, -0.02316722085243128, 1.023167220852431)]
    [InlineData(1000, 100, 1000, 130, 2.102740605622114, 0.03548845046647471, 0.0020679344393763656, 0.057932065560623636, 0.3, -0.01917939771358701, 0.6191793977135871)]
    [InlineData(5000, 500, 4900, 510, 0.6708462365743366, 0.5023184891071499, -0.007845249205093389, 0.016008514511215825, 0.04081632653061207, -0.08084315693763999, 0.16247580999886413)]
    public void Two_proportion_z_test_matches_reference_values(long n1, long x1, long n2, long x2,
        double z, double p, double low, double high, double lift, double liftLow, double liftHigh)
    {
        var c = ExperimentStats.TwoProportion(n1, x1, n2, x2);
        Close(z, c.Statistic);
        Close(p, c.PValue, 1e-8);
        Close(low, c.DifferenceLow);
        Close(high, c.DifferenceHigh);
        Close(lift, c.RelativeLift);
        Close(liftLow, c.RelativeLow);
        Close(liftHigh, c.RelativeHigh);
        Assert.Equal(p < 0.05, c.Significant);
        Assert.Null(c.DegreesOfFreedom);
    }

    [Theory]
    [InlineData(300, 4.0, 64.21404682274247, 200, 8.5, 233.91959798994975,
        3.825605684996192, 0.00016180042242849225, 272.4298074252528, 2.1842373262785215, 6.815762673721478, 1.125, 0.40565381620345, 1.84434618379655)]
    [InlineData(5, 3.0, 2.5, 6, 7.0, 14.0,
        2.3763541031440183, 0.04928433820673049, 6.9722557297949335, 0.01653130437117012, 7.983468695628829, 1.3333333333333335, -0.44034868019297413, 3.107015346859641)]
    public void Welch_t_test_matches_scipy_ttest_ind(long n1, double m1, double v1, long n2, double m2, double v2,
        double t, double p, double df, double low, double high, double lift, double liftLow, double liftHigh)
    {
        var c = ExperimentStats.Welch(n1, m1, v1, n2, m2, v2);
        Close(t, c.Statistic);
        Close(p, c.PValue, 1e-8);
        Close(df, c.DegreesOfFreedom);
        Close(low, c.DifferenceLow, 1e-8);
        Close(high, c.DifferenceHigh, 1e-8);
        Close(lift, c.RelativeLift);
        Close(liftLow, c.RelativeLow, 1e-8);
        Close(liftHigh, c.RelativeHigh, 1e-8);
        Assert.True(c.Significant);
    }

    [Fact]
    public void Equal_groups_without_variance_have_no_test_and_are_not_significant()
    {
        var w = ExperimentStats.Welch(10, 5, 0, 10, 5, 0);
        Assert.Null(w.PValue);
        Assert.Null(w.DifferenceLow);
        Assert.False(w.Significant);
        var z = ExperimentStats.TwoProportion(100, 0, 100, 0);
        Assert.Null(z.Statistic);
        Assert.Null(z.RelativeLift);
        Assert.False(z.Significant);
    }

    [Fact]
    public void Invalid_counts_are_rejected()
    {
        Assert.Throws<ValidationException>(() => ExperimentStats.TwoProportion(0, 0, 10, 1));
        Assert.Throws<ValidationException>(() => ExperimentStats.TwoProportion(10, 11, 10, 1));
        Assert.Throws<ValidationException>(() => ExperimentStats.Welch(1, 1, 0, 10, 1, 1));
    }

    [Theory]
    [InlineData(300, 200, 50, 50, 20.0, 7.744216431044088e-06, true)]
    [InlineData(200, 200, 50, 50, 0.0, 1.0, false)]
    [InlineData(480, 520, 50, 50, 1.6, 0.20590321073206466, false)]
    public void Sample_ratio_mismatch_matches_scipy_chisquare(long a, long b, int pa, int pb, double chi, double p, bool mismatch)
    {
        var srm = ExperimentStats.SampleRatioMismatch([(a, pa), (b, pb)]);
        Assert.NotNull(srm);
        Assert.Equal(chi, srm.ChiSquare, 1e-9);
        Assert.Equal(p, srm.PValue, 1e-12);
        Assert.Equal(mismatch, srm.Mismatch);
    }

    [Fact]
    public void Sample_ratio_mismatch_with_three_variants_and_zero_percent_variants()
    {
        var srm = ExperimentStats.SampleRatioMismatch([(1000, 25), (1050, 25), (2010, 50), (0, 0)]);
        Assert.NotNull(srm);
        Assert.Equal(1.625615763546798, srm.ChiSquare, 1e-9);
        Assert.Equal(0.4436107094018199, srm.PValue, 1e-9);
        Assert.Null(ExperimentStats.SampleRatioMismatch([(0, 50), (0, 50)]));
    }
}

public class ExperimentRuleTests
{
    static readonly List<FlagVariant> Variants = [new("control", 50), new("test", 50)];
    static JsonElement Json(string raw) => JsonDocument.Parse(raw).RootElement.Clone();

    [Fact]
    public void Metric_kinds_are_validated_and_normalized()
    {
        Assert.Equal(new ExperimentMetric("conversion", "purchase"), ExperimentRules.Metric(new("conversion", " purchase ")));
        var funnel = ExperimentRules.Metric(new("funnel", Steps: ["add_to_cart", "purchase"]));
        Assert.Equal(ExperimentRules.DefaultFunnelWindowSeconds, funnel.WindowSeconds);
        Assert.Equal("amount", ExperimentRules.Metric(new("revenue", "purchase", Property: "amount")).Property);
        Assert.Throws<ValidationException>(() => ExperimentRules.Metric(null));
        Assert.Throws<ValidationException>(() => ExperimentRules.Metric(new("clicks", "x")));
        Assert.Throws<ValidationException>(() => ExperimentRules.Metric(new("conversion", " ")));
        Assert.Throws<ValidationException>(() => ExperimentRules.Metric(new("conversion", "$feature_flag_called")));
        Assert.Throws<ValidationException>(() => ExperimentRules.Metric(new("funnel", Steps: ["one"])));
        Assert.Throws<ValidationException>(() => ExperimentRules.Metric(new("revenue", "purchase")));
        Assert.Throws<ValidationException>(() => ExperimentRules.Metric(new("revenue", "purchase", Property: "a'b")));
        Assert.Throws<ValidationException>(() => ExperimentRules.Metric(new("conversion", "purchase", WindowSeconds: 0)));
    }

    [Fact]
    public void Control_defaults_to_the_first_variant_and_must_exist()
    {
        Assert.Equal("control", ExperimentRules.Control(null, Variants));
        Assert.Equal("test", ExperimentRules.Control("test", Variants));
        Assert.Throws<ValidationException>(() => ExperimentRules.Control("other", Variants));
        Assert.Throws<ValidationException>(() => ExperimentRules.Control(null, []));
    }

    [Fact]
    public void Variants_are_locked_on_any_key_percentage_or_order_change()
    {
        Assert.True(ExperimentRules.SameVariants(Variants, [new("control", 50), new("test", 50)]));
        Assert.False(ExperimentRules.SameVariants(Variants, [new("control", 40), new("test", 60)]));
        Assert.False(ExperimentRules.SameVariants(Variants, [new("test", 50), new("control", 50)]));
        Assert.False(ExperimentRules.SameVariants(Variants, [new("control", 50), new("b", 50)]));
        Assert.False(ExperimentRules.SameVariants(Variants, []));
    }

    [Fact]
    public void Results_range_runs_from_the_start_to_the_end_or_now()
    {
        var now = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);
        var start = now.AddDays(-3);
        Assert.Equal((start, now), ExperimentRules.Range(start, null, now));
        Assert.Equal((start, now.AddDays(-1)), ExperimentRules.Range(start, now.AddDays(-1), now));
        Assert.Equal((start, now), ExperimentRules.Range(start, now.AddDays(5), now));
        Assert.Throws<ValidationException>(() => ExperimentRules.Range(null, null, now));
        Assert.Throws<ValidationException>(() => ExperimentRules.Range(now.AddHours(1), null, now));
        Assert.Throws<ValidationException>(() => ExperimentRules.Range(now.AddDays(-400), null, now));
    }

    [Fact]
    public void Metric_json_round_trips()
    {
        var metric = new ExperimentMetric("funnel", Steps: ["a", "b"], WindowSeconds: 3600);
        var json = ExperimentRules.MetricJson(metric);
        Assert.Equal("""{"kind":"funnel","steps":["a","b"],"window_seconds":3600}""", json);
        var parsed = ExperimentRules.ParseMetric(json);
        Assert.Equal(metric.Steps, parsed.Steps);
        Assert.Equal(3600, parsed.WindowSeconds);
        Assert.Null(parsed.Filters);
    }

    [Fact]
    public void Metric_filters_must_be_event_scope_and_at_most_five()
    {
        var filter = new Filter("event", "source", "eq", Json("\"banner\""));
        Assert.Equal([filter], ExperimentRules.Metric(new("conversion", "purchase", Filters: [filter])).Filters);
        Assert.Null(ExperimentRules.Metric(new("conversion", "purchase", Filters: [])).Filters);
        Assert.Throws<ValidationException>(() =>
            ExperimentRules.Metric(new("conversion", "purchase", Filters: [new Filter("person", "plan", "eq", Json("\"pro\""))])));
        Assert.Throws<ValidationException>(() =>
            ExperimentRules.Metric(new("conversion", "purchase", Filters: Enumerable.Range(0, 6).Select(_ => filter).ToList())));
        Assert.Throws<ValidationException>(() =>
            ExperimentRules.Metric(new("funnel", Steps: ["a", "b"], Filters: [new Filter("cohort", "7", "in", null)])));
    }

    [Fact]
    public void Metric_json_round_trips_with_filters()
    {
        var metric = new ExperimentMetric("conversion", "purchase", Filters: [new Filter("event", "source", "eq", Json("\"banner\""))]);
        var json = ExperimentRules.MetricJson(metric);
        Assert.Equal("""{"kind":"conversion","event":"purchase","filters":[{"scope":"event","property":"source","op":"eq","value":"banner"}]}""", json);
        var parsed = ExperimentRules.ParseMetric(json);
        Assert.Equal("source", parsed.Filters![0].Property);
        Assert.Equal("banner", parsed.Filters[0].Value!.Value.GetString());
    }

    [Fact]
    public void Secondary_metric_filters_survive_a_repository_round_trip()
    {
        var stored = """[{"kind":"conversion","event":"exp_cart","filters":[{"scope":"event","property":"source","op":"eq","value":"banner"}]}]""";
        var normalized = ExperimentRules.SecondaryMetrics(ExperimentRules.ParseMetrics(stored));
        var json = ExperimentRules.MetricsJson(normalized);
        var parsed = ExperimentRules.ParseMetrics(json);
        Assert.Equal("banner", parsed[0].Filters![0].Value!.Value.GetString());
        var query = ExperimentSql.Build(new SqlBuilder(42, new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 10, 8, 0, 0, 0, DateTimeKind.Utc)), "flag", ["control", "test"], parsed[0]);
        Assert.Contains(query.Parameters, p => p.Value as string == "banner");
        Assert.Contains(query.Parameters, p => p.Value as string == "$.\"source\"");
    }

    [Fact]
    public void Analysis_defaults_to_fixed_horizon_without_correction()
    {
        Assert.Equal(new ExperimentAnalysis("fixed", "none", 0.1), ExperimentRules.Analysis(null));
        Assert.Equal(new ExperimentAnalysis("fixed", "none", 0.1), ExperimentRules.Analysis(new(null, null, null)));
        Assert.Equal(new ExperimentAnalysis("sequential", "holm", 0.05), ExperimentRules.Analysis(new(" sequential ", " holm ", 0.05)));
    }

    [Fact]
    public void Analysis_rejects_unknown_mode_correction_and_minimum_effect()
    {
        var mode = Assert.Throws<ValidationException>(() => ExperimentRules.Analysis(new("adaptive", null, null)));
        Assert.Equal("experiment.unknown_analysis_mode", mode.Error.Code);
        var correction = Assert.Throws<ValidationException>(() => ExperimentRules.Analysis(new(null, "bonferroni", null)));
        Assert.Equal("experiment.unknown_correction", correction.Error.Code);
        var low = Assert.Throws<ValidationException>(() => ExperimentRules.Analysis(new(null, null, 0.005)));
        Assert.Equal("experiment.minimum_effect_out_of_range", low.Error.Code);
        var high = Assert.Throws<ValidationException>(() => ExperimentRules.Analysis(new(null, null, 1.1)));
        Assert.Equal("experiment.minimum_effect_out_of_range", high.Error.Code);
    }

    [Fact]
    public void Analysis_json_round_trips()
    {
        var analysis = new ExperimentAnalysis("sequential", "bh", 0.2);
        var json = ExperimentRules.AnalysisJson(analysis);
        Assert.Equal("""{"mode":"sequential","correction":"bh","minimum_effect":0.2}""", json);
        Assert.Equal(analysis, ExperimentRules.ParseAnalysis(json));
        Assert.Equal(new ExperimentAnalysis("fixed", "none", 0.1), ExperimentRules.ParseAnalysis("{}"));
    }
}

public class ExperimentSqlTests
{
    const long Project = 42;
    static readonly DateTime From = new(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
    static readonly DateTime To = new(2026, 10, 8, 0, 0, 0, DateTimeKind.Utc);

    static SqlQuery Build(ExperimentMetric metric, params string[] variants) =>
        ExperimentSql.Build(new SqlBuilder(Project, From, To), "new-checkout", variants.Length == 0 ? ["control", "test"] : variants, metric);

    public static TheoryData<string> Kinds => new() { "conversion", "funnel", "revenue" };

    static ExperimentMetric Metric(string kind) => kind switch
    {
        "funnel" => new("funnel", Steps: ["add_to_cart", "purchase"], WindowSeconds: 3600),
        "revenue" => new("revenue", "purchase", Property: "amount"),
        _ => new("conversion", "purchase", WindowSeconds: 86400),
    };

    static JsonElement Json(string raw) => JsonDocument.Parse(raw).RootElement.Clone();

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Every_metric_keeps_the_tenant_and_time_filter_and_the_person_left_join(string kind)
    {
        var q = Build(Metric(kind));
        Assert.Contains("e.project_id = @p0", q.Sql);
        Assert.Contains("e.timestamp >= @p1", q.Sql);
        Assert.Contains("e.timestamp < @p2", q.Sql);
        Assert.Equal(Project, q.Parameters[0].Value);
        Assert.Equal(From, q.Parameters[1].Value);
        Assert.Equal(To, q.Parameters[2].Value);
        Assert.Contains("COALESCE(pdi.person_id, e.distinct_id) AS person", q.Sql);
        Assert.Contains("LEFT JOIN analytics.person_distinct_ids pdi", q.Sql);
        Assert.DoesNotContain("INNER JOIN", q.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"(?<!LEFT )JOIN", q.Sql);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Values_are_parameters_and_never_part_of_the_sql_text(string kind)
    {
        var q = ExperimentSql.Build(new SqlBuilder(Project, From, To), "x' OR 1=1 --", ["control", "b'c"], Metric(kind));
        Assert.DoesNotContain("x' OR 1=1", q.Sql);
        Assert.DoesNotContain("b'c", q.Sql);
        Assert.DoesNotContain("purchase", q.Sql);
        Assert.Contains(q.Parameters, p => p.Value as string == "x' OR 1=1 --");
        Assert.Contains(q.Parameters, p => p.Value as string == "$feature_flag_called");
        Assert.Contains(q.Parameters, p => p.Value as string == "$.\"$feature_flag\"");
        Assert.Contains(q.Parameters, p => p.Value as string == "$.\"$feature_flag_response\"");
    }

    [Fact]
    public void Exposure_uses_the_first_exposure_and_excludes_persons_with_several_variants()
    {
        var q = Build(Metric("conversion"));
        Assert.Contains("MIN(ts) AS first_ts", q.Sql);
        Assert.Contains("COUNT(DISTINCT variant) AS variants", q.Sql);
        Assert.Contains("IF(x.variants = 1, x.variant, NULL) AS variant", q.Sql);
        Assert.Contains("m.ts >= x.first_ts", q.Sql);
        Assert.Contains("m.ts <= seconds_add(x.first_ts, 86400)", q.Sql);
    }

    [Fact]
    public void Boolean_responses_are_never_variants()
    {
        var q = Build(Metric("conversion"), "control", "false", "true", "test");
        Assert.DoesNotContain(q.Parameters, p => p.Value as string is "false" or "true");
        Assert.Throws<ValidationException>(() => Build(Metric("conversion"), "false", "true"));
    }

    [Fact]
    public void Funnel_and_revenue_use_their_own_aggregates()
    {
        var funnel = Build(Metric("funnel"));
        Assert.Contains("window_funnel(3600, m.ts, 0, [", funnel.Sql);
        Assert.Contains("IF(f.lvl >= 2, 1, 0) AS value", funnel.Sql);
        Assert.DoesNotContain("seconds_add", funnel.Sql);
        var revenue = Build(Metric("revenue"));
        Assert.Contains("SUM(m.amount) AS value", revenue.Sql);
        Assert.Contains("CAST(get_json_string(e.properties, @p", revenue.Sql);
        Assert.Contains(revenue.Parameters, p => p.Value as string == "$.\"amount\"");
        Assert.Contains("VAR_SAMP(COALESCE(o.value, 0))", revenue.Sql);
    }

    [Fact]
    public void Series_buckets_the_first_exposure_and_counts_funnel_conversions()
    {
        var range = TimeRange.Between(From, To, TimeZoneInfo.Utc);
        var q = ExperimentSql.Series(new SqlBuilder(Project, From, To), "new-checkout", ["control", "test"], Metric("funnel"), "day", range, "UTC");

        Assert.Contains("e.project_id = @p0", q.Sql);
        Assert.Contains("e.timestamp >= @p1", q.Sql);
        Assert.Contains("e.timestamp < @p2", q.Sql);
        Assert.Contains("LEFT JOIN analytics.person_distinct_ids pdi", q.Sql);
        Assert.DoesNotContain("INNER JOIN", q.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("date_trunc('day', seconds_add(x.first_ts, 0)) AS bucket", q.Sql);
        Assert.Contains("SUM(IF(o.value > 0, 1, 0)) AS outcome", q.Sql);
        Assert.Contains("WHERE x.variants = 1 GROUP BY 1, 2 ORDER BY 2, 1", q.Sql);
    }

    [Fact]
    public void Series_uses_week_buckets_and_sums_revenue_values()
    {
        var from = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var range = TimeRange.Between(from, to, TimeZoneInfo.Utc);
        var q = ExperimentSql.Series(new SqlBuilder(Project, from, to), "new-checkout", ["control", "test"], Metric("revenue"), "week", range, "UTC");

        Assert.Contains("date_trunc('week', seconds_add(x.first_ts, 0)) AS bucket", q.Sql);
        Assert.Contains("SUM(m.amount) AS value", q.Sql);
        Assert.Contains("SUM(COALESCE(o.value, 0)) AS outcome", q.Sql);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Metric_filters_apply_to_goal_events_not_to_exposure(string kind)
    {
        var filter = new Filter("event", "source", "eq", Json("\"banner\""));
        var q = Build(Metric(kind) with { Filters = [filter] });

        var union = q.Sql.IndexOf("UNION ALL", StringComparison.Ordinal);
        var filterParam = q.Parameters.Single(p => (p.Value as string) == "banner").Name;
        Assert.True(union > 0);
        Assert.True(q.Sql.IndexOf(filterParam, union, StringComparison.Ordinal) > union);
        Assert.DoesNotContain(") OR e.event IN (@p", q.Sql);
        Assert.Contains("AND get_json_string(e.properties, @p", q.Sql);
        Assert.DoesNotContain("banner", q.Sql);
        Assert.Contains(q.Parameters, p => (p.Value as string) == "$.\"source\"");

        var funnel = Build(Metric("funnel") with { Filters = [filter] });
        Assert.Contains("AND get_json_string(e.properties, @p", funnel.Sql);
    }

    [Fact]
    public void Metric_without_filters_keeps_the_same_sql()
    {
        var plain = Build(Metric("conversion"));
        var empty = Build(Metric("conversion") with { Filters = [] });

        Assert.Equal(plain.Sql, empty.Sql);
        Assert.Equal(plain.Parameters, empty.Parameters);
        Assert.Contains(") OR e.event IN (@p", plain.Sql);
        Assert.DoesNotContain(plain.Parameters, p => p.Value as string == "$.\"source\"");
    }

    [Fact]
    public void Metric_filter_values_are_parameters_and_never_part_of_the_sql_text()
    {
        var q = Build(Metric("conversion") with { Filters = [new Filter("event", "source", "eq", Json("\"x' OR 1=1 --\""))] });

        Assert.DoesNotContain("x' OR 1=1", q.Sql);
        Assert.DoesNotContain("source", q.Sql);
        Assert.Contains(q.Parameters, p => p.Value as string == "x' OR 1=1 --");
        Assert.Contains(q.Parameters, p => p.Value as string == "$.\"source\"");
    }
}

public class ExperimentResultTests
{
    static Experiment Experiment(string kind, string control = "control") => new(1, "Checkout", "", 7, "new-checkout", true,
        [new("control", 50), new("test", 50)], control, ExperimentStatus.Running, new ExperimentMetric(kind, "purchase", Property: kind == "revenue" ? "amount" : null),
        [], new ExperimentAnalysis(ExperimentModes.Fixed, ExperimentCorrections.None, ExperimentRules.DefaultMinimumEffect),
        DateTime.UtcNow.AddDays(-1), null, null, null, DateTime.UtcNow, DateTime.UtcNow);

    [Fact]
    public void Conversion_results_compare_every_variant_with_the_control_and_report_exclusions()
    {
        var rows = new List<ExperimentService.VariantRow> { new("control", 200, 40, 0.2, null), new("test", 200, 60, 0.3, null), new(null, 10, 10, 1, null) };
        var r = ExperimentService.Analyse(Experiment("conversion"), rows, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow);
        Assert.Equal(10, r.ExcludedPersons);
        Assert.Equal("two_proportion_z", r.Test);
        var control = r.Variants.Single(v => v.Key == "control");
        Assert.True(control.IsControl);
        Assert.Null(control.Comparison);
        var test = r.Variants.Single(v => v.Key == "test");
        Assert.Equal(0.3, test.Mean, 1e-12);
        Assert.Equal(2.3094010767585025, test.Comparison!.Statistic!.Value, 1e-9);
        Assert.Equal(0.020921335337794035, test.Comparison.PValue!.Value, 1e-9);
        Assert.True(test.Comparison.Significant);
        Assert.NotNull(r.Srm);
        Assert.False(r.Srm.Warning);
    }

    [Fact]
    public void A_chosen_control_and_missing_variants_are_handled()
    {
        var rows = new List<ExperimentService.VariantRow> { new("control", 300, 0, 4.0, 64.21404682274247), new("test", 200, 0, 8.5, 233.91959798994975) };
        var r = ExperimentService.Analyse(Experiment("revenue", control: "test"), rows, DateTime.UtcNow.AddDays(-1), DateTime.UtcNow);
        Assert.Equal("welch_t", r.Test);
        Assert.Equal(-3.825605684996192, r.Variants.Single(v => v.Key == "control").Comparison!.Statistic!.Value, 1e-9);
        Assert.True(r.Srm!.Warning);

        var none = ExperimentService.Analyse(Experiment("conversion"), [], DateTime.UtcNow.AddDays(-1), DateTime.UtcNow);
        Assert.All(none.Variants, v => Assert.Equal(0, v.Persons));
        Assert.Null(none.Variants.Single(v => v.Key == "test").Comparison);
        Assert.Null(none.Srm);
    }

    [Fact]
    public void Cumulative_series_add_up_buckets_and_keep_empty_variants_null()
    {
        var buckets = new[] { "2026-10-01", "2026-10-02", "2026-10-03" };
        var rows = new List<ExperimentService.SeriesRow>
        {
            new("control", "2026-10-01", 10, 2),
            new("control", "2026-10-03", 10, 3),
            new("test", "2026-10-02", 5, 1),
        };

        var series = ExperimentService.CumulativeSeries(buckets, rows, ["control", "test", "empty"], true);
        var control = series.Single(s => s.Variant == "control");
        var test = series.Single(s => s.Variant == "test");
        var empty = series.Single(s => s.Variant == "empty");

        Assert.Equal([10L, 10L, 20L], control.Persons);
        Assert.Equal([20.0, 20.0, 25.0], control.Values);
        Assert.Equal([0L, 5L, 5L], test.Persons);
        Assert.Equal([null, 20.0, 20.0], test.Values);
        Assert.Equal([0L, 0L, 0L], empty.Persons);
        Assert.Equal([null, null, null], empty.Values);
    }

    [Fact]
    public void Cumulative_revenue_series_uses_the_mean_per_person()
    {
        var buckets = new[] { "2026-10-01", "2026-10-02", "2026-10-03" };
        var rows = new List<ExperimentService.SeriesRow>
        {
            new("control", "2026-10-01", 2, 10),
            new("control", "2026-10-03", 2, 30),
        };

        var series = ExperimentService.CumulativeSeries(buckets, rows, ["control"], false);

        Assert.Equal([5.0, 5.0, 10.0], series[0].Values);
        Assert.Equal([2L, 2L, 4L], series[0].Persons);
    }

    [Fact]
    public async Task Secondary_metric_failure_is_reported_on_that_metric_only()
    {
        var metric = new ExperimentMetric("conversion", "purchase");
        var r = await ExperimentService.SecondaryAsync(metric, new ExperimentAnalysis(ExperimentModes.Fixed, ExperimentCorrections.None, ExperimentRules.DefaultMinimumEffect), () => throw new InvalidOperationException("boom"), NullLogger.Instance, CancellationToken.None);
        Assert.NotNull(r.Error);
        Assert.Empty(r.Variants);
        Assert.Same(metric, r.Metric);
    }

    [Fact]
    public async Task Secondary_metric_success_returns_the_measured_results()
    {
        var results = ExperimentService.Analyse(Experiment("conversion"), [], DateTime.UtcNow.AddDays(-1), DateTime.UtcNow);
        var metric = new ExperimentMetric("conversion", "purchase");
        var r = await ExperimentService.SecondaryAsync(metric, new ExperimentAnalysis(ExperimentModes.Fixed, ExperimentCorrections.None, ExperimentRules.DefaultMinimumEffect), () => Task.FromResult(results), NullLogger.Instance, CancellationToken.None);
        Assert.Null(r.Error);
        Assert.Same(metric, r.Metric);
        Assert.Equal(results.Variants, r.Variants);
        Assert.Equal(results.Test, r.Test);
    }

    [Fact]
    public async Task Secondary_metric_failure_after_cancellation_is_rethrown()
    {
        var metric = new ExperimentMetric("conversion", "purchase");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExperimentService.SecondaryAsync(metric, new ExperimentAnalysis(ExperimentModes.Fixed, ExperimentCorrections.None, ExperimentRules.DefaultMinimumEffect),
            () => throw new OperationCanceledException(), NullLogger.Instance, new CancellationToken(true)));
    }

    [Fact]
    public void The_results_key_changes_when_analysis_changes()
    {
        var now = DateTime.UtcNow;
        var experiment = Experiment("conversion");
        var fixedKey = ExperimentService.Key(experiment, now);
        var sequentialKey = ExperimentService.Key(experiment with
        {
            Analysis = new ExperimentAnalysis(ExperimentModes.Sequential, ExperimentCorrections.Holm, 0.2),
        }, now);
        Assert.NotEqual(fixedKey, sequentialKey);
    }
}

public class SampleSizeTests
{
    [Fact]
    public void Normal_quantiles_match_reference_values()
    {
        Assert.Equal(1.959964, Distributions.NormalQuantile(0.975), 6);
        Assert.Equal(0.841621, Distributions.NormalQuantile(0.8), 6);
    }

    [Fact]
    public void Two_proportion_sample_size_matches_the_formula()
    {
        var size = ExperimentStats.ForTwoProportions(0.1, 0.2);

        Assert.Equal(3841, size.PerVariant);
        Assert.Equal(7682, size.Total);
        Assert.Equal(0.1, size.BaselineRate);
        Assert.Equal(0.2, size.RelativeLift);
        Assert.Equal(2, size.Variants);
    }

    [Fact]
    public void More_variants_multiply_the_total_but_not_the_per_variant_count()
    {
        var three = ExperimentStats.ForTwoProportions(0.1, 0.2, variants: 3);
        Assert.Equal(3841, three.PerVariant);
        Assert.Equal(11523, three.Total);
    }
}

public class ExperimentMultipleComparisonTests
{
    [Fact]
    public void Holm_adjusts_step_down_with_monotonicity()
    {
        var adjusted = ExperimentStats.Adjust([0.01, 0.04, 0.03], ExperimentCorrections.Holm);
        Assert.Equal(new double?[] { 0.03, 0.06, 0.06 }, adjusted);
    }

    [Fact]
    public void Benjamini_Hochberg_adjusts_step_up_with_monotonicity()
    {
        var adjusted = ExperimentStats.Adjust([0.01, 0.04, 0.03], ExperimentCorrections.Bh);
        Assert.Equal(new double?[] { 0.03, 0.04, 0.04 }, adjusted);
    }

    [Fact]
    public void Null_p_values_stay_null_and_are_left_out_of_the_family()
    {
        var holm = ExperimentStats.Adjust([0.01, null, 0.04], ExperimentCorrections.Holm);
        Assert.Equal(new double?[] { 0.02, null, 0.04 }, holm);
        var bh = ExperimentStats.Adjust([0.01, null, 0.04], ExperimentCorrections.Bh);
        Assert.Equal(new double?[] { 0.02, null, 0.04 }, bh);
        var none = ExperimentStats.Adjust([0.01, null, 0.04], ExperimentCorrections.None);
        Assert.Equal(new double?[] { 0.01, null, 0.04 }, none);
    }
}

public class ExperimentBayesTests
{
    static double Gamma(Random rng, double shape)
    {
        if (shape < 1) return Gamma(rng, shape + 1) * Math.Pow(rng.NextDouble(), 1 / shape);
        var d = shape - 1.0 / 3;
        var c = 1 / Math.Sqrt(9 * d);
        while (true)
        {
            double x;
            double v;
            do
            {
                var u1 = rng.NextDouble();
                var u2 = rng.NextDouble();
                x = Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
                v = 1 + c * x;
            } while (v <= 0);
            v *= v * v;
            var u = rng.NextDouble();
            if (u < 1 - 0.0331 * x * x * x * x || Math.Log(u) < 0.5 * x * x + d * (1 - v + Math.Log(v))) return d * v;
        }
    }

    static double BetaSample(Random rng, double a, double b)
    {
        var x = Gamma(rng, a);
        return x / (x + Gamma(rng, b));
    }

    static double MonteCarloProbabilityToBeat(double controlA, double controlB, double a, double b, int draws, int seed)
    {
        var rng = new Random(seed);
        var wins = 0;
        for (var i = 0; i < draws; i++)
            if (BetaSample(rng, a, b) > BetaSample(rng, controlA, controlB)) wins++;
        return (double)wins / draws;
    }

    [Fact]
    public void Conversion_probability_to_beat_matches_a_fixed_seed_monte_carlo()
    {
        var analytic = ExperimentBayes.ProbabilityToBeat(11, 91, 21, 81);
        var monteCarlo = MonteCarloProbabilityToBeat(11, 91, 21, 81, 200_000, 12345);
        Assert.True(analytic > 0.95, $"analytic {analytic:R}");
        Assert.True(Math.Abs(analytic - monteCarlo) <= 0.005, $"analytic {analytic:R}, monte carlo {monteCarlo:R}");
    }

    [Fact]
    public void Equal_conversion_posteriors_are_a_coin_flip()
    {
        Assert.Equal(0.5, ExperimentBayes.ProbabilityToBeat(11, 91, 11, 91), 3);
    }

    [Fact]
    public void Best_probabilities_sum_to_one_and_follow_the_conversion_rates()
    {
        var best = ExperimentBayes.ProbabilityToBeBest([(11, 91), (21, 81), (31, 71)]);
        Assert.Equal(1, best.Sum(), 9);
        Assert.True(best[0] < best[1] && best[1] < best[2]);
    }

    [Fact]
    public void Revenue_probability_to_beat_matches_the_closed_form()
    {
        var control = ExperimentBayes.Normal(300, 4.0, 64.21404682274247)!.Value;
        var variant = ExperimentBayes.Normal(200, 8.5, 233.91959798994975)!.Value;
        var expected = Distributions.NormalCdf((8.5 - 4.0) / Math.Sqrt(control.Variance + variant.Variance));
        Assert.Equal(expected, ExperimentBayes.NormalProbabilityToBeat(control, variant), 12);
    }

    [Fact]
    public void Revenue_best_probabilities_sum_to_one()
    {
        var best = ExperimentBayes.NormalProbabilityToBeBest(
        [
            ExperimentBayes.Normal(300, 4.0, 64.21404682274247),
            ExperimentBayes.Normal(200, 8.5, 233.91959798994975),
            ExperimentBayes.Normal(250, 6.0, 100),
        ]);
        Assert.Equal(1, best.OfType<double>().Sum(), 9);
    }
}

public class ExperimentSequentialTests
{
    [Fact]
    public void No_difference_gives_an_always_valid_p_of_one()
    {
        var result = ExperimentStats.Sequential(0, 0.05, 0.2, 0.1, true);
        Assert.Equal(1, result.PValue);
        Assert.NotNull(result.Radius);
    }

    [Fact]
    public void More_information_lowers_the_always_valid_p_for_a_fixed_effect()
    {
        var wide = ExperimentStats.Sequential(0.15, 0.1, 0.2, 0.1, true);
        var narrow = ExperimentStats.Sequential(0.15, 0.05, 0.2, 0.1, true);
        Assert.True(wide.PValue > narrow.PValue);
    }

    [Fact]
    public void The_confidence_sequence_is_wider_than_the_fixed_interval()
    {
        var result = ExperimentStats.Sequential(0.15, 0.05, 0.2, 0.1, true);
        Assert.True(result.Radius > Distributions.Z975 * 0.05);
    }

    [Fact]
    public void The_mixture_likelihood_matches_the_hand_computed_value()
    {
        const double difference = 0.15;
        const double se = 0.05;
        const double controlValue = 0.2;
        const double minimumEffect = 0.1;
        var se2 = se * se;
        var tau2 = Math.Pow(minimumEffect * controlValue, 2);
        var expected = Math.Sqrt(se2 / (se2 + tau2)) * Math.Exp(difference * difference * tau2 / (2 * se2 * (se2 + tau2)));
        Assert.Equal(expected, ExperimentStats.MsprtLambda(difference, se, controlValue, minimumEffect, true), 9);
    }
}
