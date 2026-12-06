using System.Text.Json.Serialization;

namespace ReapDeep.QueryApi.Scim;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ScimUserResource))]
[JsonSerializable(typeof(ScimUsersResponse))]
[JsonSerializable(typeof(ScimErrorBody))]
[JsonSerializable(typeof(ScimServiceProviderConfig))]
[JsonSerializable(typeof(ScimResourceTypesResponse))]
[JsonSerializable(typeof(ScimSchemasResponse))]
public partial class ScimJsonContext : JsonSerializerContext;
