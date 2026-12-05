using ReapDeep.Analytics;

namespace ReapDeep.Ingestion.Replay;

public static class ReplayPayload
{
    public static ApiError? Validate(string? value, int maxDecodedBytes, out byte[] data)
    {
        data = [];
        if (value is not { Length: > 0 }) return ReplayErrors.DataRequired;
        var maxEncoded = ((long)maxDecodedBytes + 2) / 3 * 4;
        if (value.Length > maxEncoded) return ReplayErrors.DataTooLarge;
        try
        {
            data = Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            return ReplayErrors.InvalidData;
        }
        return data.Length > maxDecodedBytes ? ReplayErrors.DataTooLarge : null;
    }
}
