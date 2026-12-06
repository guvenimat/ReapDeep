using System.Globalization;
using System.Text;
using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.Analytics.Groups;

namespace ReapDeep.Analytics.Sql;

public sealed record SqlQuery(string Sql, IReadOnlyList<(string Name, object Value)> Parameters);

public sealed record CohortRef(long Id, string Name, long Version);

public sealed class SqlBuilder
{
    public const int MaxFilters = 50;
    public const string PersonExpr = "COALESCE(pdi.person_id, e.distinct_id)";
    public static readonly string[] FilterOps = ["eq", "neq", "contains", "not_contains", "in", "is_set", "is_not_set"];

    readonly List<(string Name, object Value)> _params = [];
    readonly List<string> _where = [];
    readonly List<string> _personWhere = [];
    readonly List<(string Id, string Version, bool Exclude, string? AsOf)> _cohorts = [];
    readonly Dictionary<string, string> _groupAliases = new(StringComparer.Ordinal);
    int _filterCount;
    bool _joinPdi;
    bool _joinPersons;

    public SqlBuilder(long projectId, DateTime fromUtc, DateTime toUtc)
    {
        _where.Add($"e.project_id = {P(projectId)}");
        _where.Add($"e.timestamp >= {P(fromUtc)}");
        _where.Add($"e.timestamp < {P(toUtc)}");
    }

    public IReadOnlyList<(string Name, object Value)> Parameters => _params;

    public SqlQuery Build(string sql) => new(sql, _params.ToArray());

    public string P(object value)
    {
        var name = "@p" + _params.Count;
        _params.Add((name, value));
        return name;
    }

    public void Where(string condition) => _where.Add(condition);

    public string WhereClause() => string.Join(" AND ", _where);

    public string Person()
    {
        _joinPdi = true;
        return PersonExpr;
    }

    public void RequirePersons() => _joinPdi = _joinPersons = true;

    public void AddFilters(IEnumerable<Filter>? filters, IReadOnlyDictionary<long, CohortRef>? cohorts = null)
    {
        if (filters is null) return;
        var list = filters as IReadOnlyCollection<Filter> ?? filters.ToList();
        _filterCount += list.Count;
        Ensure.That(_filterCount <= MaxFilters, QueryErrors.TooManyFilters(MaxFilters));
        foreach (var f in list)
        {
            if (f.Scope == "cohort") InCohort(Cohort(f, cohorts), exclude: f.Op == "not_in", asOf: f.AsOf);
            else
            {
                Ensure.That(f.Scope == "group" || f.GroupType is null, GroupErrors.TypeOnlyForGroupScope);
                (f.Scope == "person" ? _personWhere : _where).Add(Condition(f));
            }
        }
    }

    public void InCohort(CohortRef cohort, bool exclude = false, string? asOf = null)
    {
        if (asOf is not null)
            Ensure.That(DateOnly.TryParseExact(asOf, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                QueryErrors.MustDateYyyyMmDdFormat);
        _cohorts.Add((P(cohort.Id), P(cohort.Version), exclude, asOf is null ? null : P(asOf)));
    }

    string CohortJoins(string alias) => string.Concat(_cohorts.Select((c, i) =>
        $" LEFT {(c.Exclude ? "ANTI" : "SEMI")} JOIN {(c.AsOf is null ? "analytics.cohort_members" : "analytics.cohort_members_history")} cm{i} " +
        $"ON cm{i}.project_id = {alias}.project_id AND cm{i}.distinct_id = {alias}.distinct_id AND cm{i}.cohort_id = {c.Id}" +
        (c.AsOf is null ? $" AND cm{i}.version = {c.Version}" : $" AND cm{i}.snapshot_day = CAST({c.AsOf} AS DATE)")));

    public static long CohortId(Filter f) => long.TryParse(f.Property, out var id) && id > 0
        ? id
        : throw new ValidationException(QueryErrors.CohortFilterNeedsCohortIdProperty(f.Property));

    static CohortRef Cohort(Filter f, IReadOnlyDictionary<long, CohortRef>? cohorts)
    {
        Ensure.That(f.Op is "in" or "not_in", QueryErrors.InvalidOpCohortFilter(f.Op));
        var id = CohortId(f);
        return cohorts is not null && cohorts.TryGetValue(id, out var cohort) ? cohort : throw new ValidationException(QueryErrors.UnknownCohort(id));
    }

    public string GroupProperty(string groupType, string property)
    {
        GroupRules.ValidateType(groupType);
        ColumnMapper.Validate(property);
        if (!_groupAliases.TryGetValue(groupType, out var alias))
        {
            alias = "g" + _groupAliases.Count;
            _groupAliases[groupType] = alias;
        }
        return $"get_json_string({alias}.properties, {P(ColumnMapper.JsonPath(property))})";
    }

    public string GroupJoins(string alias)
    {
        if (_groupAliases.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var (groupType, groupAlias) in _groupAliases)
            sb.Append(" LEFT JOIN analytics.`groups` ").Append(groupAlias)
                .Append(" ON ").Append(groupAlias).Append(".project_id = ").Append(alias).Append(".project_id")
                .Append(" AND ").Append(groupAlias).Append(".group_type = ").Append(P(groupType))
                .Append(" AND ").Append(groupAlias).Append(".group_key = ")
                .Append(ColumnMapper.GroupKey(this, groupType, alias));
        return sb.ToString();
    }

    public string Condition(Filter f)
    {
        Ensure.That(FilterOps.Contains(f.Op), QueryErrors.InvalidFilterOp(f.Op));
        if (f.Scope == "group") Ensure.That(f.GroupType is not null, GroupErrors.TypeRequiredForGroupScope);
        var expr = f.Scope == "group" ? GroupProperty(f.GroupType!, f.Property) : ColumnMapper.Expression(this, f.Scope, f.Property);
        return f.Op switch
        {
            "eq" => $"{expr} = {P(Scalar(f))}",
            "neq" => $"({expr} IS NULL OR {expr} <> {P(Scalar(f))})",
            "contains" => $"{expr} LIKE {P("%" + EscapeLike(Scalar(f)) + "%")}",
            "not_contains" => $"({expr} IS NULL OR {expr} NOT LIKE {P("%" + EscapeLike(Scalar(f)) + "%")})",
            "in" => $"{expr} IN ({string.Join(", ", List(f).Select(v => P(v)))})",
            "is_set" => $"{expr} IS NOT NULL",
            "is_not_set" => $"{expr} IS NULL",
            _ => throw new ValidationException(QueryErrors.InvalidFilterOp(f.Op)),
        };
    }

    public string Select(string select, string? groupBy = null, string? orderBy = null, int? limit = null)
    {
        var sb = new StringBuilder("SELECT ").Append(select).Append(" FROM analytics.events e").Append(CohortJoins("e"));
        if (_joinPdi) sb.Append(PersonJoins("e"));
        sb.Append(GroupJoins("e"));
        sb.Append(" WHERE ").AppendJoin(" AND ", _where.Concat(_personWhere));
        if (groupBy is not null) sb.Append(" GROUP BY ").Append(groupBy);
        if (orderBy is not null) sb.Append(" ORDER BY ").Append(orderBy);
        if (limit is not null) sb.Append(" LIMIT ").Append(limit.Value);
        return sb.ToString();
    }

    public string EventsOnly(string select, string groupBy)
    {
        var grouped = $"SELECT {select} FROM analytics.events e{GroupJoins("e")} WHERE {string.Join(" AND ", _where)} GROUP BY {groupBy}";
        return _cohorts.Count == 0 ? grouped : $"SELECT a.* FROM ({grouped}) a{CohortJoins("a")}";
    }

    public string PersonJoins(string alias)
    {
        var sb = new StringBuilder(" LEFT JOIN analytics.person_distinct_ids pdi ON ")
            .Append(alias).Append(".project_id = pdi.project_id AND ").Append(alias).Append(".distinct_id = pdi.distinct_id AND pdi.is_deleted = 0");
        if (_joinPersons)
            sb.Append(" LEFT JOIN analytics.persons p ON ").Append(alias).Append(".project_id = p.project_id AND pdi.person_id = p.person_id AND p.is_deleted = 0");
        return sb.ToString();
    }

    public string PersonWhere() => _personWhere.Count == 0 ? "" : " WHERE " + string.Join(" AND ", _personWhere);

    static string Scalar(Filter f) => f.Value is { } v ? ToText(v) : throw new ValidationException(QueryErrors.FilterRequiresValue(f.Property));

    static IEnumerable<string> List(Filter f) => f.Value is { ValueKind: JsonValueKind.Array } arr && arr.GetArrayLength() is > 0 and <= 1000
        ? arr.EnumerateArray().Select(ToText)
        : throw new ValidationException(QueryErrors.FilterRequiresArrayValues(f.Property));

    static string ToText(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString()!,
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.GetRawText(),
        _ => throw new ValidationException(QueryErrors.FilterValueMustStringNumberBoolean),
    };

    static string EscapeLike(string s) => s.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
}
