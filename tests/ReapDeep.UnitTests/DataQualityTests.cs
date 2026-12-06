using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using ReapDeep.Analytics.DataQuality;
using ReapDeep.Ingestion.Definitions;
using ReapDeep.QueryApi.DataQuality;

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

public class SchemaSuggestionRulesTests
{
    static readonly string[] Events = ["Sign Up", "purchase"];
    static readonly PropertyRef[] Properties = [new("event", "qa_amount"), new("person", "qa_email")];
    static readonly SimilarEventPair[] Pairs = [new("purchase", "order_completed", SimilarEventPair.Synonym)];

    [Fact]
    public void Only_sent_names_are_kept_and_texts_are_truncated()
    {
        using var doc = JsonDocument.Parse("""
            {"descriptions":[
              {"kind":"event","name":"Sign Up","description":"  Sign up  "},
              {"kind":"event","name":"invented","description":"no"},
              {"kind":"property","scope":"event","name":"qa_amount","description":"Amount"},
              {"kind":"property","scope":"person","name":"qa_amount","description":"wrong scope"},
              {"kind":"property","score":"event","name":"qa_email","description":"wrong kind"}
            ],
             "merge_notes":[
              {"a":"purchase","b":"order_completed","note":"Same thing"},
              {"a":"purchase","b":"invented","note":"No"}
            ],
             "sensitive_names":[
              {"scope":"person","name":"qa_email","reason":"email"},
              {"scope":"person","name":"qa_amount","reason":"not sent"}
            ]}
            """);
        var result = SchemaSuggestionRules.Parse(doc.RootElement, Events, Properties, Pairs, "m", false);

        Assert.Contains(result.Descriptions, d => d.Kind == "event" && d.Name == "Sign Up");
        Assert.Contains(result.Descriptions, d => d.Kind == "property" && d.Scope == "event" && d.Name == "qa_amount");
        Assert.Equal(2, result.Descriptions.Count);
        var merge = Assert.Single(result.MergeNotes);
        Assert.Equal(("purchase", "order_completed"), (merge.A, merge.B));
        var sensitive = Assert.Single(result.SensitiveNames);
        Assert.Equal(("person", "qa_email"), (sensitive.Scope, sensitive.Name));
    }

    [Fact]
    public async Task The_fake_model_builds_schema_suggestions_from_names_only()
    {
        var user = new JsonObject
        {
            ["task"] = ReapDeep.QueryApi.Ai.AiTasks.SchemaSuggestions,
            ["data"] = new JsonObject
            {
                ["events"] = new JsonArray("Sign Up"),
                ["properties"] = new JsonArray("event:qa_amount", "person:qa_email", "person:qa_phone"),
                ["similar_events"] = new JsonArray(new JsonObject { ["a"] = "Sign Up", ["b"] = "signup" }),
            },
        }.ToJsonString();
        using var doc = JsonDocument.Parse(await new ReapDeep.QueryApi.Ai.FakeChatModel().CompleteJsonAsync("", user, CancellationToken.None));
        var result = SchemaSuggestionRules.Parse(doc.RootElement, ["Sign Up"], [.. Properties, new PropertyRef("person", "qa_phone")],
            [new("Sign Up", "signup", SimilarEventPair.SimilarSpelling)], "fake", false);

        Assert.Contains(result.Descriptions, d => d.Kind == "event" && d.Description == "Tracks Sign Up");
        Assert.Contains(result.Descriptions, d => d.Kind == "property" && d.Name == "qa_amount" && d.Description == "Tracks qa amount");
        Assert.Single(result.MergeNotes);
        Assert.Equal(["qa_email", "qa_phone"], result.SensitiveNames.Select(s => s.Name).OrderBy(s => s).ToArray());
    }
}
