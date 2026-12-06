using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ReapDeep.Analytics.DataQuality;
using ReapDeep.Ingestion.Definitions;

namespace ReapDeep.UnitTests;

public class SchemaRulesTests
{
    [Fact]
    public void Names_that_normalize_the_same_are_reported()
    {
        var pairs = SchemaRules.FindSimilarEvents(["Sign Up", "sign_up", "signup", "purchase"]);

        Assert.Contains(pairs, p => p.A == "Sign Up" && p.B == "sign_up" && p.Reason == SimilarEventPair.SameNormalizedName);
        Assert.Contains(pairs, p => p.A == "Sign Up" && p.B == "signup" && p.Reason == SimilarEventPair.SameNormalizedName);
        Assert.DoesNotContain(pairs, p => p.A == "Sign Up" && p.B == "purchase");
    }

    [Fact]
    public void Synonym_groups_are_reported()
    {
        var pairs = SchemaRules.FindSimilarEvents(["purchase", "order_completed", "unrelated"]);

        var pair = Assert.Single(pairs);
        Assert.Equal(("order_completed", "purchase", SimilarEventPair.Synonym), (pair.A, pair.B, pair.Reason));
    }

    [Fact]
    public void Close_spellings_with_long_names_are_reported()
    {
        var pairs = SchemaRules.FindSimilarEvents(["product_view", "product_views"]);

        var pair = Assert.Single(pairs);
        Assert.Equal(SimilarEventPair.SimilarSpelling, pair.Reason);
    }

    [Fact]
    public void Short_names_are_not_compared_by_spelling()
    {
        Assert.Empty(SchemaRules.FindSimilarEvents(["click", "clik"]));
    }

    [Fact]
    public void System_events_are_excluded_and_there_are_no_self_pairs()
    {
        Assert.Empty(SchemaRules.FindSimilarEvents(["$pageview", "pageview"]));
        Assert.Empty(SchemaRules.FindSimilarEvents(["purchase"]));
    }

    [Fact]
    public void The_pair_list_is_capped()
    {
        var names = new[] { "event", "event_", "event-", "event ", "Event", "EVENT", "event.", "event!", "event?", "event,", "event#" };

        Assert.Equal(SchemaRules.MaxSimilarPairs, SchemaRules.FindSimilarEvents(names, SchemaRules.MaxSimilarPairs).Count);
        Assert.Equal(3, SchemaRules.FindSimilarEvents(names, 3).Count);
    }

    [Fact]
    public void Damerau_levenshtein_counts_a_transposition_as_one_edit()
    {
        Assert.Equal(1, SchemaRules.DamerauLevenshtein("abcd", "abdc"));
        Assert.Equal(1, SchemaRules.DamerauLevenshtein("signup", "singup"));
        Assert.Equal(2, SchemaRules.DamerauLevenshtein("abcd", "badc"));
    }

    [Fact]
    public void Type_conflicts_require_more_than_one_type()
    {
        var conflicts = new List<TypeConflict>
        {
            new("event", "one", ["number"], "number"),
            new("person", "two", ["number", "string"], "number"),
        };

        var result = Assert.Single(SchemaRules.FindTypeConflicts(conflicts));
        Assert.Equal(("person", "two"), (result.Scope, result.Name));
    }
}

public class DefinitionTrackerTypeTests
{
    static Dictionary<string, JsonElement> Props(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    [Fact]
    public void Each_distinct_property_type_is_enqueued_once_per_hour()
    {
        var tracker = new DefinitionTracker(NullLogger<DefinitionTracker>.Instance);
        tracker.Observe(1, "purchase", Props("""{"qa_amount":5}"""));
        tracker.Observe(1, "purchase", Props("""{"qa_amount":"5"}"""));
        tracker.Observe(1, "purchase", Props("""{"qa_amount":6}"""));
        tracker.Observe(1, "purchase", Props("""{"qa_amount":true}"""));

        var definitions = tracker.Drain(100).Where(d => d.Key.Name == "qa_amount").ToList();
        Assert.Equal(["boolean", "number", "string"], definitions.Select(d => d.Type).OrderBy(t => t, StringComparer.Ordinal));
        Assert.All(definitions, d => Assert.Equal(DefinitionScope.EventProperty, d.Key.Scope));
    }

    [Fact]
    public void Person_properties_are_tracked_by_type_too()
    {
        var tracker = new DefinitionTracker(NullLogger<DefinitionTracker>.Instance);
        tracker.Observe(1, "$identify", Props("""{"$set":{"qa_plan":"pro"}}"""));
        tracker.Observe(1, "$identify", Props("""{"$set":{"qa_plan":3}}"""));

        var definitions = tracker.Drain(100).Where(d => d.Key.Name == "qa_plan").ToList();
        Assert.Equal(["number", "string"], definitions.Select(d => d.Type).OrderBy(t => t, StringComparer.Ordinal));
        Assert.All(definitions, d => Assert.Equal(DefinitionScope.PersonProperty, d.Key.Scope));
    }

    [Fact]
    public void Event_names_are_still_recorded_once()
    {
        var tracker = new DefinitionTracker(NullLogger<DefinitionTracker>.Instance);
        tracker.Observe(1, "purchase", null);
        tracker.Observe(1, "purchase", null);

        var definitions = tracker.Drain(100).Where(d => d.Key.Scope == DefinitionScope.Event).ToList();
        Assert.Single(definitions);
        Assert.Equal("purchase", definitions[0].Key.Name);
        Assert.Null(definitions[0].Type);
    }
}
