using System.Text.Json.Serialization;

namespace ReapDeep.Destinations;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(DestinationSecrets))]
[JsonSerializable(typeof(WebhookConfig))]
[JsonSerializable(typeof(KafkaConfig))]
[JsonSerializable(typeof(S3Config))]
[JsonSerializable(typeof(ClickHouseConfig))]
[JsonSerializable(typeof(BigQueryConfig))]
[JsonSerializable(typeof(ServiceAccountKey))]
[JsonSerializable(typeof(DestinationWebhookPayload))]
public partial class DestinationJsonContext : JsonSerializerContext;
