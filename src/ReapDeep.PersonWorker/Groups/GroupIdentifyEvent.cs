using System.Globalization;
using System.Text.Json;
using ReapDeep.Analytics.Groups;
using ReapDeep.PersonWorker.Identity;

namespace ReapDeep.PersonWorker.Groups;

public sealed record GroupChanges(string? Set, string? SetOnce, string? Unset);

public sealed record GroupIdentifyEvent(long ProjectId, string DistinctId, string GroupType, string GroupKey, GroupChanges Changes,
    long TimestampMicros)
{
    static readonly byte[] EventToken = "\"$groupidentify\""u8.ToArray();

    public static bool MayBeRelevant(ReadOnlySpan<byte> message) => message.IndexOf(EventToken) >= 0;

    public static GroupIdentifyEvent? Parse(byte[] message)
    {
        try
        {
            using var doc = JsonDocument.Parse(message);
            var root = doc.RootElement;
            if (!root.TryGetProperty("event", out var eventName) || eventName.ValueKind != JsonValueKind.String ||
                eventName.GetString() != GroupRules.IdentifyEvent) return null;
            if (!root.TryGetProperty("project_id", out var project) || !project.TryGetInt64(out var projectId)) return null;
            if (!root.TryGetProperty("distinct_id", out var distinct) || distinct.ValueKind != JsonValueKind.String) return null;
            var distinctId = distinct.GetString();
            if (string.IsNullOrEmpty(distinctId)) return null;
            if (!root.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object) return null;
            if (!props.TryGetProperty("$group_type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String) return null;
            if (!props.TryGetProperty("$group_key", out var keyElement) || keyElement.ValueKind != JsonValueKind.String) return null;
            var type = typeElement.GetString();
            var key = keyElement.GetString();
            if (!GroupRules.IsValidType(type) || !GroupRules.IsValidKey(key)) return null;

            string? set = null, setOnce = null, unset = null;
            if (props.TryGetProperty("$group_set", out var s) && s.ValueKind == JsonValueKind.Object) set = s.GetRawText();
            if (props.TryGetProperty("$group_set_once", out var so) && so.ValueKind == JsonValueKind.Object) setOnce = so.GetRawText();
            if (props.TryGetProperty("$group_unset", out var u)) unset = IdentityEvent.UnsetKeys(u);

            return new GroupIdentifyEvent(projectId, distinctId, type!, key!, new GroupChanges(set, setOnce, unset),
                TimestampMicrosOf(root));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    static long TimestampMicrosOf(JsonElement root) =>
        root.TryGetProperty("timestamp", out var ts) && ts.ValueKind == JsonValueKind.String &&
        DateTime.TryParseExact(ts.GetString(), "yyyy-MM-dd HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
            ? IdentityEvent.ToMicros(parsed)
            : IdentityEvent.ToMicros(DateTime.UtcNow);
}
