using System.Text.Json;
using ReapDeep.Destinations;

namespace ReapDeep.UnitTests;

public class DestinationWebhookTests
{
    static DestinationEvent Event(long projectId = 1, string name = "purchase") =>
        DestinationEvent.TryParse(JsonSerializer.SerializeToUtf8Bytes(new
        {
            project_id = projectId,
            @event = name,
            distinct_id = "u1",
            event_id = "e1",
            inserted_at = "2026-12-05 12:00:00.000000",
            properties = new { },
        }))!;

    [Fact]
    public void Payload_has_destination_delivery_and_raw_events()
    {
        var payload = DestinationWebhookPayloadBuilder.Build(7, "7:1:42", [Event()]);
        using var json = JsonDocument.Parse(DestinationWebhookPayloadBuilder.Serialize(payload));
        Assert.Equal(7, json.RootElement.GetProperty("destination_id").GetInt64());
        Assert.Equal("7:1:42", json.RootElement.GetProperty("delivery_id").GetString());
        Assert.Equal("e1", json.RootElement.GetProperty("events")[0].GetProperty("event_id").GetString());
        Assert.Equal("purchase", json.RootElement.GetProperty("events")[0].GetProperty("event").GetString());
    }

    [Fact]
    public void Signature_matches_the_alert_webhook_scheme()
    {
        var body = "hello"u8.ToArray();
        Assert.Equal("sha256=" + WebhookSignature.Hex("key", body), WebhookSignature.Sign("key", body));
    }

    [Fact]
    public void Event_parser_keeps_project_event_and_ids()
    {
        var parsed = Event(9, "refund");
        Assert.Equal(9, parsed.ProjectId);
        Assert.Equal("refund", parsed.EventName);
        Assert.Equal("e1", parsed.EventId);
        Assert.Equal("u1", parsed.DistinctId);
    }
}

public class DestinationWebhookBlockedTests
{
    [Fact]
    public async Task Blocked_target_is_not_retryable()
    {
        using var sender = new ReapDeep.Destinations.WebhookHttpSender(allowPrivate: false);
        var result = await sender.SendAsync(new Uri("http://127.0.0.1:9/"), "x"u8.ToArray(), new Dictionary<string, string>(),
            TimeSpan.FromSeconds(2), CancellationToken.None);
        Assert.Null(result.Status);
        Assert.False(result.Retryable);
    }
}
