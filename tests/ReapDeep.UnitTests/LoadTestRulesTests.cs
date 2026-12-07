using ReapDeep.LoadTest;

namespace ReapDeep.UnitTests;

public class LoadTestRulesTests
{
    static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ReapDeep.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }

    [Fact]
    public void Test_scripts_never_rebuild_the_stack_on_start()
    {
        var local = Path.Combine(FindRoot(), "deploy", "local");
        var scripts = Directory.GetFiles(local, "*-test.ps1").Append(Path.Combine(local, "load-test.ps1")).Distinct();
        foreach (var script in scripts)
            Assert.DoesNotContain("up -d --build", File.ReadAllText(script), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData(" trends ", 1)]
    [InlineData("trends,funnels", 2)]
    [InlineData("trends, funnels ,web", 3)]
    public void Scenario_filter_splits_trimmed_names(string? filter, int count) =>
        Assert.Equal(count, ScenarioSelection.Parse(filter).Count);

    [Fact]
    public void Scenario_filter_matches_family_or_id()
    {
        Assert.True(ScenarioSelection.Includes("trends,funnels", "funnels", "6"));
        Assert.True(ScenarioSelection.Includes("6", "funnels", "6"));
        Assert.False(ScenarioSelection.Includes("web", "funnels", "6"));
        Assert.True(ScenarioSelection.Includes(null, "funnels", "6"));
    }

    [Fact]
    public void Scenario_filter_is_case_insensitive() =>
        Assert.True(ScenarioSelection.Includes("TRENDS", "trends", "1"));

    [Theory]
    [InlineData("7", 7)]
    [InlineData("0", 1)]
    [InlineData("-3", 1)]
    [InlineData("120", 65)]
    [InlineData("", 1)]
    [InlineData(null, 1)]
    [InlineData("not-a-number", 1)]
    public void Retry_after_parses_seconds_and_caps(string? value, int expected) =>
        Assert.Equal(expected, RetryAfter.Seconds(value, new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc)));

    [Fact]
    public void Retry_after_parses_http_date()
    {
        var now = new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(30, RetryAfter.Seconds("Sun, 06 Dec 2026 00:00:30 GMT", now));
    }
}
