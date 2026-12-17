using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using ReapDeep.Analytics.DataQuality;
using ReapDeep.Analytics.Privacy;
using ReapDeep.Ingestion.Definitions;
using ReapDeep.Ingestion.Privacy;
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
        using var doc = JsonDocument.Parse((await new ReapDeep.QueryApi.Ai.FakeChatModel().CompleteJsonAsync("", user, CancellationToken.None)).Content);
        var result = SchemaSuggestionRules.Parse(doc.RootElement, ["Sign Up"], [.. Properties, new PropertyRef("person", "qa_phone")],
            [new("Sign Up", "signup", SimilarEventPair.SimilarSpelling)], "fake", false);

        Assert.Contains(result.Descriptions, d => d.Kind == "event" && d.Description == "Tracks Sign Up");
        Assert.Contains(result.Descriptions, d => d.Kind == "property" && d.Name == "qa_amount" && d.Description == "Tracks qa amount");
        Assert.Single(result.MergeNotes);
        Assert.Equal(["qa_email", "qa_phone"], result.SensitiveNames.Select(s => s.Name).OrderBy(s => s).ToArray());
    }
}

public class SensitiveDataRulesTests
{
    static string Tckn(string firstNine)
    {
        var odd = 0;
        var even = 0;
        for (var i = 0; i < 9; i += 2) odd += firstNine[i] - '0';
        for (var i = 1; i < 8; i += 2) even += firstNine[i] - '0';
        var tenth = ((odd * 7 - even) % 10 + 10) % 10;
        var sum = firstNine.Sum(c => c - '0') + tenth;
        return firstNine + tenth + (sum % 10);
    }

    [Theory]
    [InlineData("qa.user@example.com")]
    [InlineData("Contact: qa.user@example.org.")]
    [InlineData("mailto:someone@example.com")]
    public void Emails_are_detected(string value) =>
        Assert.Equal(SensitiveKind.Email, SensitiveDataRules.Classify(value));

    [Theory]
    [InlineData("+90 100 000 00 01")]
    [InlineData("0100 000 00 01")]
    [InlineData("tel:+90-100-000-00-01")]
    public void Phones_are_detected(string value) =>
        Assert.Equal(SensitiveKind.Phone, SensitiveDataRules.Classify(value));

    [Fact]
    public void A_checksum_valid_national_id_is_detected()
    {
        var value = Tckn("100000001");
        Assert.Equal("10000000146", value);
        Assert.Equal(SensitiveKind.NationalId, SensitiveDataRules.Classify(value));
        Assert.Equal(SensitiveKind.NationalId, SensitiveDataRules.Classify($"customer {value} created"));
    }

    [Theory]
    [InlineData("4111 1111 1111 1111")]
    [InlineData("4111-1111-1111-1111")]
    [InlineData("card 4111111111111111")]
    public void Card_numbers_are_detected(string value) =>
        Assert.Equal(SensitiveKind.Card, SensitiveDataRules.Classify(value));

    [Theory]
    [InlineData("2026-10-29")]
    [InlineData("1234567890")]
    [InlineData("0123456789")]
    [InlineData("a@b")]
    [InlineData("19.99")]
    [InlineData("hello world")]
    [InlineData("10000000147")]
    [InlineData("4111 1111 1111 1112")]
    [InlineData("+90 100 000")]
    public void Ordinary_values_are_not_flagged(string value) =>
        Assert.Null(SensitiveDataRules.Classify(value));

    [Fact]
    public void Length_limits_are_applied()
    {
        Assert.Null(SensitiveDataRules.Classify("a@b.c"));
        Assert.Null(SensitiveDataRules.Classify(new string('a', 257)));
    }
}

public class SensitiveDataTrackerTests
{
    static Dictionary<string, JsonElement> Props(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    static Dictionary<string, JsonElement> One(string name, string value) =>
        new() { [name] = JsonSerializer.SerializeToElement(value) };

    [Fact]
    public void Event_and_person_values_are_found_once()
    {
        var tracker = new SensitiveDataTracker(NullLogger<SensitiveDataTracker>.Instance);
        tracker.Observe(1, "signup", Props("""{"qa_contact":"qa.user@example.com","$set":{"qa_phone":"+90 100 000 00 01"}}"""));
        tracker.Observe(1, "signup", Props("""{"qa_contact":"qa.user@example.com","$set":{"qa_phone":"+90 100 000 00 01"}}"""));

        var findings = tracker.Drain(10);
        Assert.Contains(findings, f => f is { Scope: "event", Property: "qa_contact", Kind: "email", Event: "signup" });
        Assert.Contains(findings, f => f is { Scope: "person", Property: "qa_phone", Kind: "phone", Event: "signup" });
        Assert.Equal(2, findings.Count);
        Assert.Empty(tracker.Drain(10));
    }

    [Fact]
    public void Skipped_names_and_non_strings_are_ignored()
    {
        var tracker = new SensitiveDataTracker(NullLogger<SensitiveDataTracker>.Instance);
        tracker.Observe(1, "signup", Props("""
            {"$ip":"qa.user@example.com","$groups":{"x":"qa.user@example.org"},
             "$feature_flag":"qa.user@example.com","$lib":"qa.user@example.com",
             "qa_count":4111111111111111,
             "$set":{"$lib_version":"4111 1111 1111 1111"}}
            """));

        Assert.Empty(tracker.Drain(10));
    }

    [Fact]
    public void Data_is_checked_per_project()
    {
        var tracker = new SensitiveDataTracker(NullLogger<SensitiveDataTracker>.Instance);
        tracker.Observe(1, "signup", Props("""{"qa_contact":"qa.user@example.com"}"""));
        tracker.Observe(2, "signup", Props("""{"qa_contact":"qa.user@example.com"}"""));

        Assert.Equal(2, tracker.Drain(10).Select(f => f.ProjectId).Distinct().Count());
    }

    [Fact]
    public void The_property_cap_drops_new_names_but_keeps_refreshing_known_ones()
    {
        var now = 1_000_000L;
        var tracker = new SensitiveDataTracker(NullLogger<SensitiveDataTracker>.Instance) { Clock = () => now };
        for (var i = 0; i < DefinitionTracker.MaxPerProjectScope; i++)
            tracker.Observe(1, "signup", One($"qa_{i}", "qa.user@example.com"));

        Assert.Equal(DefinitionTracker.MaxPerProjectScope, tracker.Drain(20_000).Count);
        tracker.Observe(1, "signup", One("qa_over_cap", "qa.user@example.com"));
        Assert.Empty(tracker.Drain(10));

        now += 3_600_001;
        tracker.Observe(1, "signup", One("qa_0", "qa.user@example.com"));
        var refreshed = Assert.Single(tracker.Drain(10));
        Assert.Equal("qa_0", refreshed.Property);
    }
}
