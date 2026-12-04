namespace ReapDeep.Ingestion.Capture;

public static class IdempotencyKey
{
    public const string Header = "Idempotency-Key";
    public const string ReplayHeader = "Idempotent-Replay";
    public const int MaxLength = 200;

    public static bool TryParse(string? value, out string? key)
    {
        key = null;
        if (value is null) return true;
        var trimmed = value.Trim();
        if (trimmed.Length is 0 or > MaxLength || trimmed.Any(c => c is < '!' or > '~')) return false;
        key = trimmed;
        return true;
    }
}
