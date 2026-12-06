using System.Diagnostics;
using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Cohorts;
using ReapDeep.Analytics.Sql;
using ReapDeep.QueryApi.Actions;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.QueryApi.Metadata;
using ReapDeep.QueryApi.Persons;

namespace ReapDeep.QueryApi.Cohorts;

public sealed class CohortService(CohortRepository cohorts, PersonRepository persons, StarRocksClient starRocks, ActionRepository actions,
    MetadataRepository metadata)
{
    public const int MaxBreakdownCohorts = 5;
    public const int MaxStaticMembers = 100_000;
    const int MaxPersonDistinctIds = 1000;
    static readonly JsonElement EmptyObject = JsonText.Parse("{}");

    public async Task<CohortPreviewResponse> PreviewAsync(ProjectContext project, CohortDefinition? definition, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var query = CohortSql.Count(project.ProjectId, await NormalizeAsync(project, definition, ct), DateTime.UtcNow);
        var count = (await starRocks.QueryAsync(query, r => Convert.ToInt64(r.GetValue(0)), ct)).Single();
        return new CohortPreviewResponse(count, sw.Elapsed.TotalMilliseconds);
    }

    public async Task<CohortDefinition> NormalizeAsync(ProjectContext project, CohortDefinition? definition, CancellationToken ct)
    {
        var normalized = CohortRules.Normalize(definition);
        var names = normalized.Groups!.SelectMany(g => g.Conditions!)
            .Where(c => c.Action is { Length: > 0 }).Select(c => c.Action!)
            .Distinct(StringComparer.Ordinal).ToArray();
        if (names.Length == 0) return normalized;

        var found = await actions.ResolveAsync(project.ProjectId, names, ct);
        return normalized with
        {
            Groups = normalized.Groups!.Select(g => g with
            {
                Conditions = g.Conditions!.Select(c => c.Action is { Length: > 0 } action
                    ? c with { Events = found.TryGetValue(action, out var events) ? events : throw new ValidationException(CohortErrors.UnknownActionName(action)) }
                    : c).ToList(),
            }).ToList(),
        };
    }

    public async Task ValidateReferencesAsync(ProjectContext project, CohortDefinition definition, CancellationToken ct)
    {
        var meta = await metadata.GetAsync(project.ProjectId, ct);
        var events = meta.Events.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        var eventProperties = meta.EventProperties.Select(p => p.Name).Concat(meta.EventColumns).ToHashSet(StringComparer.Ordinal);
        var personProperties = meta.PersonProperties.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

        foreach (var condition in definition.Groups!.SelectMany(g => g.Conditions!))
        {
            if (condition.Type is ConditionTypes.Performed or ConditionTypes.NotPerformed)
            {
                if (condition.Action is null) CheckEvent(condition.Event);
                foreach (var filter in condition.Filters ?? []) CheckFilter(filter);
            }
            else if (condition.Type == ConditionTypes.RfmSegment)
            {
                CheckEvent(condition.Event);
            }
            else if (condition.Type == ConditionTypes.Funnel)
            {
                foreach (var step in condition.Steps!) CheckEvent(step);
                foreach (var filter in (condition.StepFilters ?? []).SelectMany(f => f)) CheckFilter(filter);
            }
            else if (condition.Type == ConditionTypes.PersonProperty)
            {
                CheckOperator(condition.Op);
                if (!personProperties.Contains(condition.Property!)) throw new ValidationException(CohortErrors.UnknownProperty(condition.Property, "person"));
            }
        }

        void CheckEvent(string? name)
        {
            if (!events.Contains(name ?? "")) throw new ValidationException(CohortErrors.UnknownEvent(name));
        }

        void CheckFilter(Filter filter)
        {
            CheckOperator(filter.Op);
            if (!eventProperties.Contains(filter.Property)) throw new ValidationException(CohortErrors.UnknownProperty(filter.Property, "event"));
        }

        static void CheckOperator(string? op)
        {
            if (!SqlBuilder.FilterOps.Contains(op ?? "")) throw new ValidationException(CohortErrors.FilterOperatorNotAllowed(op));
        }
    }

    public async Task<CohortPersonsResponse?> PersonsAsync(ProjectContext project, long id, string? after, int limit, CancellationToken ct)
    {
        if (await cohorts.GetAsync(project.ProjectId, id, ct) is not { } cohort) return null;
        if (cohort.ActiveVersion is not { } version) throw new CohortNotReadyException(id, cohort.Row.Name, cohort.Row.Status);

        var keys = await starRocks.QueryAsync(CohortSql.PersonsPage(project.ProjectId, id, version, after, limit), r => r.GetString(0), ct);
        return new CohortPersonsResponse(await DescribeAsync(project, keys, ct), keys.Count == limit ? keys[^1] : null);
    }

    public async Task<PersonCohortsResponse> OfPersonAsync(ProjectContext project, string key, CancellationToken ct)
    {
        var person = Ensure.NotBlank(key, "person_id");
        Ensure.That(person.Length <= 200, CohortErrors.PersonIdCharacters);
        var active = await cohorts.ActiveAsync(project.ProjectId, ct);
        if (active.Count == 0) return new PersonCohortsResponse([]);

        var ids = await cohorts.PersonDistinctIdsAsync(project.ProjectId, person, MaxPersonDistinctIds, ct);
        var hits = (await starRocks.QueryAsync(CohortSql.MembershipsOf(project.ProjectId, ids),
            r => (Cohort: Convert.ToInt64(r.GetValue(0)), Version: Convert.ToInt64(r.GetValue(1))), ct)).ToHashSet();
        return new PersonCohortsResponse(active
            .Where(c => hits.Contains((c.Id, c.ActiveVersion)))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => new PersonCohort(c.Id, c.Name, c.Kind, c.CalculatedAt)).ToList());
    }

    public async Task<List<CohortPerson>> DescribeAsync(ProjectContext project, IReadOnlyList<string> keys, CancellationToken ct)
    {
        var identified = keys.Select(k => Guid.TryParse(k, out var g) ? g : (Guid?)null).OfType<Guid>().ToArray();
        var known = (await persons.GetManyAsync(project.ProjectId, identified, ct)).ToDictionary(p => p.Id);
        return keys.Select(k => known.TryGetValue(k, out var p)
            ? new CohortPerson(p.Id, p.IsIdentified, p.DistinctIds, p.Properties)
            : new CohortPerson(k, false, [k], EmptyObject)).ToList();
    }

    public async Task<IReadOnlyDictionary<long, CohortRef>> ResolveAsync(ProjectContext project, IEnumerable<Filter>? filters, Breakdown? breakdown,
        CancellationToken ct)
    {
        var ids = (filters ?? []).Where(f => f.Scope == "cohort").Select(SqlBuilder.CohortId).ToList();
        if (breakdown?.Scope == "cohort")
        {
            var breakdownIds = breakdown.CohortIds ?? [];
            Ensure.That(breakdownIds.Count is > 0 and <= MaxBreakdownCohorts, CohortErrors.CohortBreakdownNeedsCohortIds(MaxBreakdownCohorts));
            ids.AddRange(breakdownIds);
        }
        if (ids.Count == 0) return new Dictionary<long, CohortRef>();

        var found = (await cohorts.ReferencesAsync(project.ProjectId, ids.Distinct().ToArray(), ct)).ToDictionary(c => c.Id);
        foreach (var id in ids)
            if (!found.ContainsKey(id)) throw new CohortNotFoundException(id);
        return found;
    }

    public async Task<List<string>> StaticMembersAsync(ProjectContext project, List<string>? members, CancellationToken ct)
    {
        var ids = (members ?? []).Select(m => m.Trim()).Where(m => m.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        Ensure.That(ids.Length is > 0 and <= MaxStaticMembers, CohortErrors.StaticCohortNeedsMembers(MaxStaticMembers));
        Ensure.That(ids.All(m => m.Length <= 200), CohortErrors.MemberIdCharacters);
        return await cohorts.ResolveDistinctIdsAsync(project.ProjectId, ids, ct);
    }
}
