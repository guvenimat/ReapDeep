using System.Text.Json.Serialization;

namespace ReapDeep.Destinations;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BigQueryDataset))]
[JsonSerializable(typeof(BigQueryTable))]
[JsonSerializable(typeof(BigQueryJob))]
[JsonSerializable(typeof(BigQueryErrorResponse))]
[JsonSerializable(typeof(BigQueryTokenResponse))]
[JsonSerializable(typeof(BigQueryTableDefinition))]
public partial class BigQueryJsonContext : JsonSerializerContext;
