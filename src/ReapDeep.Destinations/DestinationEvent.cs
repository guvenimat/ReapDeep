using System.Text.Json;

namespace ReapDeep.Destinations;

public sealed record DestinationEvent(byte[] Raw, long ProjectId, string EventName, string EventId, string DistinctId, DateTime InsertedAt)
{
    public static DestinationEvent? TryParse(byte[] raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (!root.TryGetProperty("project_id", out var project) || !project.TryGetInt64(out var projectId)) return null;
            if (!root.TryGetProperty("event", out var name) || name.ValueKind != JsonValueKind.String) return null;
            if (!root.TryGetProperty("event_id", out var id) || id.ValueKind != JsonValueKind.String) return null;
            if (!root.TryGetProperty("distinct_id", out var distinct) || distinct.ValueKind != JsonValueKind.String) return null;
            var inserted = DateTime.UtcNow;
            if (root.TryGetProperty("inserted_at", out var at) && at.ValueKind == JsonValueKind.String &&
                DateTime.TryParse(at.GetString(), null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed))
                inserted = parsed;
            return new DestinationEvent(raw, projectId, name.GetString()!, id.GetString()!, distinct.GetString()!, inserted);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
