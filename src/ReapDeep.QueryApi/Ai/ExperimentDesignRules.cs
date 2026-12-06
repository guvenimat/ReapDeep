using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Experiments;

namespace ReapDeep.QueryApi.Ai;

public sealed record ExperimentDesignSuggestion(string Name, string EntryEvent, string GoalEvent, List<string> SecondaryEvents, string Rationale);

public sealed record ExperimentDesignMath(
    double BaselineRate, double DailyTraffic, long SampleSizePerVariant, long TotalSample, long? EstimatedDays, List<string> Warnings);

public static class ExperimentDesignRules
{
    public const double Alpha = 0.05;
    public const double Power = 0.8;
    public const int WindowDays = 28;
    public const int MaxEstimatedDays = 90;
    public const long WindowSeconds = 7 * 24 * 3600;

    public const string Instructions = """
        Task: suggest an A/B experiment design from a hypothesis. Use only event names from data.events. Pick an entry event that starts the flow,
        a goal event that proves the hypothesis, and up to three secondary events. The goal must not be a $event and entry and goal must differ.
        Reply with one JSON object: {"entry_event": string, "goal_event": string, "secondary_events": [string, at most 3],
        "rationale": string, "name": string (at most 80 characters)}.
        """;

    public static ExperimentDesignSuggestion Parse(JsonElement json, IReadOnlyCollection<string> events)
    {
        var known = events.ToHashSet(StringComparer.Ordinal);
        var entry = Text(json, "entry_event") ?? throw Invalid("entry_event is missing");
        var goal = Text(json, "goal_event") ?? throw Invalid("goal_event is missing");
        foreach (var eventName in new[] { entry, goal }) CheckEvent(eventName, known);
        if (entry == goal) throw Invalid("entry_event and goal_event must differ");
        if (goal.StartsWith('$')) throw Invalid($"goal_event must be a customer event, not {goal}");
        var secondary = new List<string>();
        if (json.TryGetProperty("secondary_events", out var raw) && raw.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in raw.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) throw Invalid("secondary_events must contain event names");
                var secondaryName = item.GetString()!.Trim();
                CheckEvent(secondaryName, known);
                if (secondaryName == goal) throw Invalid("secondary_events must not contain the goal event");
                if (secondary.Contains(secondaryName, StringComparer.Ordinal)) throw Invalid($"secondary_events contains {secondaryName} more than once");
                secondary.Add(secondaryName);
            }
        }
        if (secondary.Count > 3) throw Invalid("secondary_events must contain at most 3 events");
        var name = Text(json, "name") ?? $"Test {goal}";
        if (name.Length > 80) name = name[..80];
        var rationale = Text(json, "rationale") ?? "";
        return new ExperimentDesignSuggestion(name, entry, goal, secondary, rationale);
    }

    public static ExperimentDesignMath Compute(long entered, long converted, double minimumEffect, int variants)
    {
        var baseline = entered == 0 ? 0 : Math.Clamp((double)converted / entered, 0, 1);
        var daily = entered / (double)WindowDays;
        var warnings = new List<string>();
        if (daily <= 0) warnings.Add($"No baseline traffic in the last {WindowDays} days");
        if (baseline is <= 0 or >= 1) warnings.Add("Baseline conversion is 0% or 100%");
        if (baseline is <= 0 or >= 1 || daily <= 0) return new(baseline, daily, 0, 0, null, warnings);

        var sample = ExperimentStats.ForTwoProportions(baseline, minimumEffect, Alpha, Power, variants);
        var days = (long)Math.Ceiling(sample.Total / daily);
        if (days > MaxEstimatedDays) warnings.Add("Longer than 90 days; consider a larger minimum effect");
        return new(baseline, daily, sample.PerVariant, sample.Total, days, warnings);
    }

    static void CheckEvent(string name, IReadOnlySet<string> known)
    {
        if (!known.Contains(name)) throw Invalid($"unknown event: {name}");
    }

    static string? Text(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString()?.Trim() is { Length: > 0 } text
            ? text
            : null;

    static ValidationException Invalid(string reason) => new(AiErrors.InvalidExperimentDesign(reason));
}
