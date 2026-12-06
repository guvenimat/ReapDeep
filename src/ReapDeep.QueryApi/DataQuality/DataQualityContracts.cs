using ReapDeep.Analytics.DataQuality;

namespace ReapDeep.QueryApi.DataQuality;

public sealed record DefinitionDescriptionBody(string? Description);
public sealed record MissingDescriptions(List<string> Events, List<PropertyRef> Properties, int EventsTotal, int PropertiesTotal);
public sealed record PropertyRef(string Scope, string Name);
public sealed record SchemaReport(List<SimilarEventPair> SimilarEvents, List<TypeConflict> TypeConflicts, MissingDescriptions MissingDescriptions);
public sealed record SensitiveFindingRow(long Id, string Scope, string Property, string Kind, string ExampleEvent, long Hits,
    DateTime FirstSeenAt, DateTime LastSeenAt);
public sealed record SensitiveFindingsResponse(List<SensitiveFindingRow> Findings);
public sealed record SensitiveScanRequest(bool? SensitiveDataScan);
public sealed record SchemaSuggestionDescription(string Kind, string? Scope, string Name, string Description);
public sealed record SchemaSuggestionMerge(string A, string B, string Note);
public sealed record SchemaSuggestionSensitiveName(string Scope, string Name, string Reason);
public sealed record SchemaSuggestionsResponse(List<SchemaSuggestionDescription> Descriptions, List<SchemaSuggestionMerge> MergeNotes,
    List<SchemaSuggestionSensitiveName> SensitiveNames, string Model, bool Cached);
