using System.Text.Json;

namespace ReapDeep.Destinations;

public sealed record DestinationWebhookPayload(long DestinationId, string DeliveryId, List<JsonElement> Events);

public static class DestinationWebhookPayloadBuilder
{
    public static DestinationWebhookPayload Build(long destinationId, string deliveryId, IEnumerable<DestinationEvent> events) =>
        new(destinationId, deliveryId, [.. events.Select(e => JsonDocument.Parse(e.Raw).RootElement.Clone())]);

    public static byte[] Serialize(DestinationWebhookPayload payload) =>
        JsonSerializer.SerializeToUtf8Bytes(payload, DestinationJsonContext.Default.DestinationWebhookPayload);
}

public static class DestinationDeliveryId
{
    public static string Create(long destinationId, int partition, long firstOffset) =>
        $"{destinationId}:{partition}:{firstOffset}";
}
