using System.Text.Json;

namespace ReapDeep.Destinations;

public static class DestinationConfigParser
{
    public static WebhookConfig ParseWebhook(JsonElement config) =>
        new(RequiredString(config, "url"));

    public static KafkaConfig ParseKafka(JsonElement config)
    {
        var protocol = RequiredString(config, "security_protocol").ToUpperInvariant();
        var sasl = protocol is "SASL_PLAINTEXT" or "SASL_SSL";
        var mechanism = OptionalString(config, "sasl_mechanism")?.ToUpperInvariant();
        if (sasl && mechanism is null) mechanism = "PLAIN";
        return new KafkaConfig(RequiredString(config, "bootstrap_servers"), RequiredString(config, "topic"), protocol, sasl ? mechanism : null);
    }

    public static S3Config ParseS3(JsonElement config)
    {
        var backfill = 0;
        if (config.TryGetProperty("backfill_days", out var value) && value.ValueKind != JsonValueKind.Null)
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out backfill))
                throw new FormatException("backfill_days must be a number");
        }
        var prefix = OptionalString(config, "prefix")?.Trim('/') ?? "";
        return new S3Config(OptionalString(config, "endpoint"), RequiredString(config, "region"), RequiredString(config, "bucket"),
            prefix, OptionalBool(config, "force_path_style"), backfill);
    }

    public static DestinationSecrets ParseSecrets(JsonElement? secrets)
    {
        if (secrets is not { ValueKind: JsonValueKind.Object } value) return new DestinationSecrets(null, null, null, null, null, null);
        return new DestinationSecrets(
            OptionalString(value, "webhook_secret"),
            OptionalString(value, "sasl_username"),
            OptionalString(value, "sasl_password"),
            OptionalString(value, "ca_pem"),
            OptionalString(value, "access_key"),
            OptionalString(value, "secret_key"));
    }

    public static string RequiredString(JsonElement config, string name)
    {
        var value = OptionalString(config, name);
        if (string.IsNullOrWhiteSpace(value)) throw new FormatException($"{name} is required");
        return value;
    }

    public static string? OptionalString(JsonElement config, string name) =>
        config.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static bool OptionalBool(JsonElement config, string name) =>
        config.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
