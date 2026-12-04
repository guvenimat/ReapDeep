using ReapDeep.Analytics.Rfm;
using ReapDeep.Analytics.Sql;

namespace ReapDeep.Analytics.Cohorts;

public static class CohortRules
{
    public const int MaxGroups = 5;
    public const int MaxConditions = 10;
    public const int MaxWithinDays = 90;
    public const int MaxCount = 10_000;
    public const int MaxConditionFilters = 5;
    public const int MaxFunnelSteps = 8;
    public const long MaxFunnelWindowSeconds = 90L * 86400;
    public const string Dropped = "dropped";
    public const string Converted = "converted";
    static readonly string[] CountOps = ["gte", "lte", "eq"];

    public static CohortDefinition Normalize(CohortDefinition? definition)
    {
        var groups = definition?.Groups ?? [];
        Ensure.That(groups.Count is > 0 and <= MaxGroups, CohortRuleErrors.GroupCount(MaxGroups));
        Ensure.That(groups.Sum(g => g.Conditions?.Count ?? 0) <= MaxConditions, CohortRuleErrors.TooManyConditions(MaxConditions));

        return new CohortDefinition(groups.Select(g =>
        {
            var conditions = g.Conditions ?? [];
            Ensure.That(conditions.Count > 0, CohortRuleErrors.GroupNeedsLeastCondition);
            Ensure.That(conditions.Any(c => ConditionTypes.DefinesPopulation(c.Type)),
                CohortRuleErrors.GroupNeedsPerformedEventPersonProperty);
            return new CohortGroup(conditions.Select(NormalizeCondition).ToList());
        }).ToList());
    }

    static CohortCondition NormalizeCondition(CohortCondition c)
    {
        Ensure.OneOf(c.Type, "type", ConditionTypes.All);
        Ensure.That(string.IsNullOrWhiteSpace(c.Action) || c.Type is ConditionTypes.Performed or ConditionTypes.NotPerformed,
            CohortRuleErrors.ActionNeedsEventCondition);

        if (c.Type == ConditionTypes.PersonProperty)
        {
            ColumnMapper.Validate(c.Property ?? "");
            Ensure.That(!string.IsNullOrEmpty(c.Op), CohortRuleErrors.ConditionRequiresOp(c.Property));
            return new CohortCondition(c.Type, Property: c.Property, Op: c.Op, Value: c.Value);
        }

        if (c.Type == ConditionTypes.RfmSegment)
        {
            var segments = (c.Segments ?? []).Distinct().ToList();
            Ensure.That(segments.Count > 0, CohortRuleErrors.RfmSegmentConditionNeedsLeastSegment);
            foreach (var s in segments) Ensure.OneOf(s, "segments", RfmSegments.Keys);
            var window = c.WithinDays ?? RfmSql.WindowDays[^1];
            Ensure.That(RfmSql.WindowDays.Contains(window), CohortRuleErrors.RfmWindowNotAllowed(string.Join(" | ", RfmSql.WindowDays)));
            return new CohortCondition(c.Type, Event: string.IsNullOrWhiteSpace(c.Event) ? RfmSql.DefaultEvent : Ensure.NotBlank(c.Event, "event"),
                WithinDays: window, Segments: segments);
        }

        if (c.Type == ConditionTypes.Funnel)
        {
            var steps = (c.Steps ?? []).Select(s => Ensure.NotBlank(s, "steps")).ToList();
            Ensure.That(steps.Count is >= 2 and <= MaxFunnelSteps, CohortRuleErrors.FunnelConditionNeedsSteps(MaxFunnelSteps));
            var outcome = Ensure.OneOf(c.Outcome ?? Dropped, "outcome", [Dropped, Converted]);
            var step = c.Step ?? 1;
            Ensure.That(outcome == Dropped ? step >= 1 && step < steps.Count : step >= 2 && step <= steps.Count,
                outcome == Dropped ? CohortRuleErrors.FunnelStepOutOfRange(Dropped, 1, steps.Count - 1) : CohortRuleErrors.FunnelStepOutOfRange(Converted, 2, steps.Count));
            var window = c.WindowSeconds ?? 86400;
            Ensure.That(window is >= 60 and <= MaxFunnelWindowSeconds, CohortRuleErrors.FunnelWindowOutOfRange);
            Ensure.That(c.WithinDays is >= 1 and <= MaxWithinDays, CohortRuleErrors.WithinDaysMustBetween(MaxWithinDays));
            var stepFilters = c.StepFilters;
            if (stepFilters is not null)
            {
                Ensure.That(stepFilters.Count == steps.Count, CohortRuleErrors.StepFiltersPerStep);
                stepFilters = stepFilters
                    .Select(f => NormalizeEventFilters(f, CohortRuleErrors.FunnelStepFilterScope) ?? [])
                    .ToList();
                if (stepFilters.All(f => f.Count == 0)) stepFilters = null;
            }
            return new CohortCondition(c.Type, WithinDays: c.WithinDays, Steps: steps, Step: step, Outcome: outcome,
                WindowSeconds: window, StepFilters: stepFilters);
        }

        var action = string.IsNullOrWhiteSpace(c.Action) ? null : c.Action.Trim();
        Ensure.That(action is null || action.Length <= 100, CohortRuleErrors.ActionTooLong);
        var eventName = action ?? Ensure.NotBlank(c.Event, "event");
        Ensure.That(c.WithinDays is >= 1 and <= MaxWithinDays, CohortRuleErrors.WithinDaysMustBetween(MaxWithinDays));
        if (c.Type == ConditionTypes.NotPerformed)
            return new CohortCondition(c.Type, Event: eventName, WithinDays: c.WithinDays, Action: action, Events: action is null ? null : c.Events);

        var countOp = Ensure.OneOf(c.CountOp ?? "gte", "count_op", CountOps);
        var count = Ensure.InRange(c.Count ?? 1, 1, MaxCount, "count");
        var filters = NormalizeEventFilters(c.Filters, CohortRuleErrors.PerformedEventFilterScope);
        return new CohortCondition(c.Type, Event: eventName, CountOp: countOp, Count: count, WithinDays: c.WithinDays,
            Filters: filters, Action: action, Events: action is null ? null : c.Events);
    }

    public static List<Filter>? NormalizeEventFilters(IEnumerable<Filter>? filters, ApiError scopeError)
    {
        var list = (filters ?? []).ToList();
        Ensure.That(list.Count <= MaxConditionFilters, CohortRuleErrors.TooManyConditionFilters(MaxConditionFilters));
        Ensure.That(list.All(f => (f.Scope ?? "event") == "event"), scopeError);
        return list.Count == 0 ? null : list;
    }
}
