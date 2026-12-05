using ReapDeep.Analytics;
using ReapDeep.QueryApi.Alerts;

namespace ReapDeep.UnitTests;

public class AlertRootCauseTests
{
    static ValidationException Fails(params RootCauseDimension[] dimensions) =>
        Assert.Throws<ValidationException>(() => AlertRules.NormalizeRootCauseDimensions(dimensions));

    [Fact]
    public void Six_extra_dimensions_are_refused()
    {
        var error = Fails(Enumerable.Range(0, 6).Select(i => new RootCauseDimension("event", $"p{i}")).ToArray());
        Assert.Equal("alert.too_many_root_cause_dimensions", error.Error.Code);
    }

    [Fact]
    public void A_dimension_scope_must_be_event_or_person()
    {
        var error = Fails(new RootCauseDimension("cohort", "plan"));
        Assert.Equal("alert.root_cause_dimension_scope", error.Error.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a\"b")]
    [InlineData("a b/c")]
    public void A_dimension_property_uses_the_column_mapper_name_rule(string property)
    {
        var error = Fails(new RootCauseDimension("event", property));
        Assert.Equal("alert.root_cause_dimension_property", error.Error.Code);
    }

    [Fact]
    public void Dimensions_that_repeat_a_default_are_dropped()
    {
        Assert.Empty(AlertRules.NormalizeRootCauseDimensions(
            [new RootCauseDimension("event", "$device_type"), new RootCauseDimension("event", "$browser")]));
    }

    [Fact]
    public void Country_is_a_default_root_cause_dimension() =>
        Assert.Contains(AlertRules.DefaultRootCauseDimensions, d => d.Scope == "event" && d.Property == "$country_code");

    [Fact]
    public void Duplicate_extra_dimensions_are_kept_once()
    {
        var normalized = AlertRules.NormalizeRootCauseDimensions(
            [new RootCauseDimension("event", "plan"), new RootCauseDimension("event", "plan")]);

        Assert.Equal([new RootCauseDimension("event", "plan")], normalized);
    }

    [Fact]
    public void Five_extra_dimensions_are_kept()
    {
        var normalized = AlertRules.NormalizeRootCauseDimensions(
            Enumerable.Range(0, 5).Select(i => new RootCauseDimension(i % 2 == 0 ? "event" : "person", $"p{i}")).ToArray());

        Assert.Equal(5, normalized.Count);
    }
}
