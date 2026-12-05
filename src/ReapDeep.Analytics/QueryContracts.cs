using System.Text.Json;

namespace ReapDeep.Analytics;

public sealed record Filter(string? Scope, string Property, string Op, JsonElement? Value, string? AsOf = null, string? GroupType = null);
public sealed record Breakdown(string? Scope, string Property, int? Limit, List<long>? CohortIds = null, string? GroupType = null);
public sealed record Series(string Event, string? Metric, string? Property = null, string? Action = null, List<string>? Events = null,
    string? GroupType = null);
public sealed record FunnelStep(string Event, List<Filter>? Filters, string? Action = null, List<string>? Events = null);
