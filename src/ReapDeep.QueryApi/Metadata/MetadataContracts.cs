namespace ReapDeep.QueryApi.Metadata;

public sealed record EventDefinition(string Name, DateTime LastSeenAt, string Description);
public sealed record PropertyDefinition(string Name, string? Type, DateTime LastSeenAt, string Description);
public sealed record GroupTypeMetadata(string Name, List<string> Properties);
public sealed record MetadataResponse(List<EventDefinition> Events, List<string> EventColumns, List<PropertyDefinition> EventProperties,
    List<PropertyDefinition> PersonProperties, List<GroupTypeMetadata> GroupTypes);
