using System.Buffers;
using System.Text.Json;

namespace ReapDeep.Destinations;

public static class DestinationTestEvent
{
    public static byte[] Build(long projectId)
    {
        var now = DateTime.UtcNow;
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("project_id", projectId);
            writer.WriteString("event", DestinationTest.EventName);
            writer.WriteString("timestamp", now.ToString("yyyy-MM-dd HH:mm:ss.ffffff"));
            writer.WriteString("distinct_id", DestinationTest.DistinctId);
            writer.WriteString("event_id", $"test-{Guid.CreateVersion7()}");
            writer.WriteNull("ip");
            writer.WriteNull("session_id");
            writer.WriteNull("current_url");
            writer.WriteNull("host");
            writer.WriteNull("pathname");
            writer.WriteNull("referrer");
            writer.WriteNull("referring_domain");
            writer.WriteNull("utm_source");
            writer.WriteNull("utm_medium");
            writer.WriteNull("utm_campaign");
            writer.WriteNull("utm_term");
            writer.WriteNull("utm_content");
            writer.WriteNull("browser");
            writer.WriteNull("browser_version");
            writer.WriteNull("os");
            writer.WriteNull("os_version");
            writer.WriteNull("device_type");
            writer.WriteNull("screen_width");
            writer.WriteNull("screen_height");
            writer.WriteNull("lib");
            writer.WriteNull("lib_version");
            writer.WriteNull("item_id");
            writer.WriteStartObject("properties");
            writer.WriteEndObject();
            writer.WriteString("inserted_at", now.ToString("yyyy-MM-dd HH:mm:ss.ffffff"));
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }
}
