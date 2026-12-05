using ReapDeep.Analytics.RootCause;

namespace ReapDeep.UnitTests;

public class RootCauseStatsTests
{
    static readonly DateTime CurrentFrom = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
    static readonly DateTime CurrentTo = new(2026, 12, 5, 13, 0, 0, DateTimeKind.Utc);
    static readonly DateTime BaselineFrom = new(2026, 12, 5, 11, 0, 0, DateTimeKind.Utc);
    static readonly DateTime BaselineTo = CurrentFrom;

    static RootCauseDimensionInput Dimension(string property, params RootCausePoint[] rows) => new("event", property, rows);
    static RootCausePoint P(string value, double current, double baseline) => new(value, current, baseline);

    [Fact]
    public void Contributions_of_exhaustive_segments_sum_to_one()
    {
        var result = RootCauseStats.Compute("total", "hour", CurrentFrom, CurrentTo, BaselineFrom, BaselineTo, 100, 70,
            [Dimension("$device_type", P("mobile", 30, 10), P("desktop", 70, 60))]);

        Assert.Equal(30, result.Delta);
        Assert.Equal(2, result.SegmentsTested);
        Assert.Equal(20.0 / 30.0, result.Dimensions[0].Segments[0].Contribution!.Value, 6);
        Assert.Equal(10.0 / 30.0, result.Dimensions[0].Segments[1].Contribution!.Value, 6);
        Assert.Equal(20.0 / 30.0, result.Dimensions[0].Explained, 6);
        Assert.Equal(20.0 / 30.0 + 10.0 / 30.0, result.TopSegments.Sum(s => s.Contribution!.Value), 6);
        Assert.Equal(30.0 / 70.0 * 100, result.ChangePct!.Value, 6);
    }

    [Fact]
    public void Opposite_sign_segments_are_not_top_segments()
    {
        var result = RootCauseStats.Compute("total", "hour", CurrentFrom, CurrentTo, BaselineFrom, BaselineTo, 110, 100,
            [Dimension("$device_type", P("mobile", 60, 40), P("desktop", 50, 60))]);

        var top = Assert.Single(result.TopSegments);
        Assert.Equal("mobile", top.Value);
        Assert.Equal(2.0, top.Contribution!.Value, 6);
        Assert.Equal(2.0, result.Dimensions[0].Explained, 6);
    }

    [Fact]
    public void Zero_total_delta_gives_empty_top_and_null_contributions()
    {
        var result = RootCauseStats.Compute("total", "hour", CurrentFrom, CurrentTo, BaselineFrom, BaselineTo, 100, 100,
            [Dimension("$device_type", P("mobile", 60, 50), P("desktop", 40, 50))]);

        Assert.Equal(0, result.Delta);
        Assert.Empty(result.TopSegments);
        Assert.All(result.Dimensions[0].Segments, s => Assert.Null(s.Contribution));
        Assert.Equal(0, result.ChangePct!.Value);
        Assert.Equal(0, result.Dimensions[0].Explained);
    }

    [Fact]
    public void Zero_baseline_gives_null_change_percent()
    {
        var result = RootCauseStats.Compute("total", "hour", CurrentFrom, CurrentTo, BaselineFrom, BaselineTo, 10, 0,
            [Dimension("$device_type", P("mobile", 10, 0))]);

        Assert.Null(result.ChangePct);
        Assert.Null(result.Dimensions[0].Segments[0].ShareBaseline);
        Assert.Null(result.Dimensions[0].Segments[0].PValue);
    }

    [Fact]
    public void Sum_metric_has_no_p_value_or_significance()
    {
        var result = RootCauseStats.Compute("sum", "hour", CurrentFrom, CurrentTo, BaselineFrom, BaselineTo, 100, 80,
            [Dimension("plan", P("pro", 50, 30), P("free", 50, 50))]);

        Assert.All(result.TopSegments, s => Assert.Null(s.PValue));
        Assert.All(result.TopSegments, s => Assert.False(s.Significant));
        Assert.All(result.Dimensions[0].Segments, s => Assert.Null(s.PValue));
    }

    [Fact]
    public void Bonferroni_marks_only_segments_below_the_corrected_threshold()
    {
        var result = RootCauseStats.Compute("total", "hour", CurrentFrom, CurrentTo, BaselineFrom, BaselineTo, 1000, 800,
            [Dimension("$device_type", P("mobile", 600, 300), P("desktop", 350, 300))]);

        Assert.Equal(2, result.SegmentsTested);
        Assert.True(result.TopSegments[0].Significant);
        Assert.False(result.TopSegments[1].Significant);
    }

    [Fact]
    public void Segments_below_five_observations_are_excluded_from_top()
    {
        var result = RootCauseStats.Compute("total", "hour", CurrentFrom, CurrentTo, BaselineFrom, BaselineTo, 100, 90,
            [Dimension("$device_type", P("tiny", 2, 1), P("mobile", 98, 89))]);

        Assert.DoesNotContain(result.TopSegments, s => s.Value == "tiny");
        Assert.Contains(result.TopSegments, s => s.Value == "mobile");
    }

    [Fact]
    public void Top_segments_are_capped_and_sorted_by_contribution()
    {
        var dimensions = Enumerable.Range(0, 6)
            .Select(i => Dimension($"p{i}", P("v", 10, 0)))
            .ToList();
        var result = RootCauseStats.Compute("total", "hour", CurrentFrom, CurrentTo, BaselineFrom, BaselineTo, 60, 0, dimensions);

        Assert.Equal(5, result.TopSegments.Count);
        Assert.True(result.TopSegments.Zip(result.TopSegments.Skip(1)).All(p => p.First.Contribution >= p.Second.Contribution));
    }

    [Fact]
    public void Dimensions_are_sorted_by_explained_then_scope_and_property()
    {
        var result = RootCauseStats.Compute("total", "hour", CurrentFrom, CurrentTo, BaselineFrom, BaselineTo, 100, 60,
            [Dimension("a", P("v", 20, 0)), Dimension("b", P("v", 30, 0))]);

        Assert.Equal("b", result.Dimensions[0].Property);
        Assert.Equal("a", result.Dimensions[1].Property);
    }

    [Fact]
    public void None_value_is_kept_as_a_segment()
    {
        var result = RootCauseStats.Compute("total", "hour", CurrentFrom, CurrentTo, BaselineFrom, BaselineTo, 10, 5,
            [Dimension("$referring_domain", P("$none", 10, 5))]);

        Assert.Equal("$none", result.Dimensions[0].Segments[0].Value);
    }
}
