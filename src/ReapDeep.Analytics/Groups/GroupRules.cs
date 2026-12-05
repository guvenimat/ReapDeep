using System.Text;
using System.Text.RegularExpressions;

namespace ReapDeep.Analytics.Groups;

public static partial class GroupRules
{
    public const string Property = "$groups";
    public const string IdentifyEvent = "$groupidentify";
    public const int DefaultMaxTypes = 5;
    public const int MaxKeyBytes = 200;
    public const int MaxUnsetKeys = 1000;

    [GeneratedRegex("^[a-z][a-z0-9_]{0,39}$")]
    private static partial Regex TypePattern();

    public static bool IsValidType(string? type) => type is not null && TypePattern().IsMatch(type);

    public static void ValidateType(string? type) =>
        Ensure.That(IsValidType(type), GroupErrors.InvalidType(type));

    public static bool IsValidKey(string? key) =>
        !string.IsNullOrEmpty(key) && Encoding.UTF8.GetByteCount(key) <= MaxKeyBytes;

    public static void ValidateKey(string? key) =>
        Ensure.That(IsValidKey(key), GroupErrors.InvalidKey());
}
