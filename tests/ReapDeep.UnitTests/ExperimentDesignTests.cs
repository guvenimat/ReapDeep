using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Experiments;
using ReapDeep.QueryApi.Ai;

namespace ReapDeep.UnitTests;

public class ExperimentDesignTests
{
    static readonly string[] Events = ["product_viewed", "add_to_cart", "purchase", "checkout_started"];

    static ExperimentDesignSuggestion Parse(string json) => ExperimentDesignRules.Parse(JsonDocument.Parse(json).RootElement, Events);

    [Fact]
    public void A_valid_design_keeps_the_model_events()
    {
        var design = Parse("""
            {"entry_event":"product_viewed","goal_event":"purchase","secondary_events":["add_to_cart","checkout_started"],
             "rationale":"See whether the flow converts.","name":"Checkout test"}
            """);

        Assert.Equal("Checkout test", design.Name);
        Assert.Equal("product_viewed", design.EntryEvent);
        Assert.Equal("purchase", design.GoalEvent);
        Assert.Equal(["add_to_cart", "checkout_started"], design.SecondaryEvents);
    }

    [Theory]
    [InlineData("""{"entry_event":"not_here","goal_event":"purchase"}""")]
    [InlineData("""{"entry_event":"product_viewed","goal_event":"$pageview"}""")]
    [InlineData("""{"entry_event":"product_viewed","goal_event":"$feature_flag_called"}""")]
    [InlineData("""{"entry_event":"purchase","goal_event":"purchase"}""")]
    [InlineData("""{"entry_event":"product_viewed","goal_event":"purchase","secondary_events":["purchase"]}""")]
    [InlineData("""{"entry_event":"product_viewed","goal_event":"purchase","secondary_events":["add_to_cart","add_to_cart"]}""")]
    [InlineData("""{"entry_event":"product_viewed","goal_event":"purchase","secondary_events":["add_to_cart","checkout_started","product_viewed","purchase"]}""")]
    public void Invalid_designs_are_rejected(string json)
    {
        var error = Assert.Throws<ValidationException>(() => Parse(json));
        Assert.Equal("ai.invalid_experiment_design", error.Error.Code);
    }

    [Fact]
    public void Duration_uses_the_existing_sample_size_and_daily_traffic()
    {
        var math = ExperimentDesignRules.Compute(2800, 280, 0.2, 2);

        Assert.Equal(0.1, math.BaselineRate, 9);
        Assert.Equal(100, math.DailyTraffic, 9);
        Assert.Equal(3841, math.SampleSizePerVariant);
        Assert.Equal(7682, math.TotalSample);
        Assert.Equal(77, math.EstimatedDays);
        Assert.Empty(math.Warnings);
    }

    [Fact]
    public void Zero_traffic_has_no_estimate_and_warns()
    {
        var math = ExperimentDesignRules.Compute(0, 0, 0.1, 2);

        Assert.Equal(0, math.BaselineRate);
        Assert.Equal(0, math.DailyTraffic);
        Assert.Equal(0, math.SampleSizePerVariant);
        Assert.Equal(0, math.TotalSample);
        Assert.Null(math.EstimatedDays);
        Assert.Contains("No baseline traffic in the last 28 days", math.Warnings);
        Assert.Contains("Baseline conversion is 0% or 100%", math.Warnings);
    }

    [Theory]
    [InlineData(1000, 0)]
    [InlineData(1000, 1000)]
    public void A_zero_or_full_baseline_has_no_estimate(long entered, long converted)
    {
        var math = ExperimentDesignRules.Compute(entered, converted, 0.1, 2);

        Assert.Null(math.EstimatedDays);
        Assert.Equal(0, math.TotalSample);
        Assert.Contains("Baseline conversion is 0% or 100%", math.Warnings);
    }

    [Fact]
    public void A_long_estimate_warns_about_the_ninety_day_limit()
    {
        var math = ExperimentDesignRules.Compute(280, 28, 0.1, 2);

        Assert.Equal(2951, math.EstimatedDays);
        Assert.Contains("Longer than 90 days; consider a larger minimum effect", math.Warnings);
    }

    [Fact]
    public void The_prompt_contains_no_data_rows()
    {
        Assert.DoesNotContain("distinct_id", ExperimentDesignRules.Instructions, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("person_id", ExperimentDesignRules.Instructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("data.events", ExperimentDesignRules.Instructions);
    }
}
