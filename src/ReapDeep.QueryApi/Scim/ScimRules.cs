using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;

namespace ReapDeep.QueryApi.Scim;

public enum ScimFilterAttribute
{
    UserName,
    ExternalId,
}

public sealed record ScimFilter(ScimFilterAttribute Attribute, string Value);

public sealed partial class ScimPatchPlan
{
    public bool ActiveSet { get; set; }
    public bool Active { get; set; }
    public bool DisplayNameSet { get; set; }
    public string? DisplayName { get; set; }
    public bool ExternalIdSet { get; set; }
    public string? ExternalId { get; set; }
    public bool GivenNameSet { get; set; }
    public string? GivenName { get; set; }
    public bool FamilyNameSet { get; set; }
    public string? FamilyName { get; set; }
    public bool UserNameSet { get; set; }
    public string? UserName { get; set; }
}

public sealed record ScimUserInput(string UserName, string? ExternalId, string DisplayName);

public sealed record ScimProblem(int Status, ApiError Error, string? ScimType = null);

public static partial class ScimRules
{
    public const string TokenPrefix = "scim_";
    public const int MaxExternalId = 255;
    public const int MaxDisplayName = 100;
    public const int MaxEmail = 254;
    public const int MaxBodyBytes = 65_536;
    public const int DefaultPageSize = 100;

    public const string Uniqueness = "uniqueness";
    public const string InvalidFilter = "invalidFilter";
    public const string InvalidValue = "invalidValue";
    public const string InvalidSyntax = "invalidSyntax";
    public const string Mutability = "mutability";
    public const string NoTarget = "noTarget";

    public static string NewToken() => TokenPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string token) => ApiKeyAuthenticator.HashKey(token);

    public static bool IsProtected(string? role) => role is Roles.Owner or Roles.Admin;

    public static bool UserNameDiffers(string current, string? requested) =>
        requested is null || !string.Equals(current, requested, StringComparison.OrdinalIgnoreCase);

    public static bool IsEmailConflict(string sqlState, string? constraintName) =>
        sqlState == PostgresErrorCodes.UniqueViolation && constraintName == "users_email_key";

    public static bool IsExternalIdConflict(string sqlState, string? constraintName) =>
        sqlState == PostgresErrorCodes.UniqueViolation && constraintName == "scim_users_organization_external";

    public static string PartitionKey(ScimRepository.ScimTokenRecord? token, string? ipAddress) =>
        token is { } valid ? $"scim:token:{valid.Id}" : $"scim:ip:{ipAddress ?? "unknown"}";

    public static string OperationOf(string method, PathString path)
    {
        var value = (path.Value ?? "").TrimEnd('/');
        if (value.Equals("/scim/v2/ServiceProviderConfig", StringComparison.OrdinalIgnoreCase)) return "discovery.serviceProviderConfig";
        if (value.Equals("/scim/v2/ResourceTypes", StringComparison.OrdinalIgnoreCase)) return "discovery.resourceTypes";
        if (value.Equals("/scim/v2/Schemas", StringComparison.OrdinalIgnoreCase)) return "discovery.schemas";
        if (!value.StartsWith("/scim/v2/Users", StringComparison.OrdinalIgnoreCase)) return "unknown";
        if (value.Equals("/scim/v2/Users", StringComparison.OrdinalIgnoreCase))
            return method.Equals("POST", StringComparison.OrdinalIgnoreCase) ? "users.create" : "users.list";
        return method.ToUpperInvariant() switch
        {
            "GET" => "users.get",
            "PUT" => "users.replace",
            "PATCH" => "users.patch",
            "DELETE" => "users.delete",
            _ => "users.unknown",
        };
    }

    public static string? BearerToken(HttpRequest request)
    {
        var value = request.Headers.Authorization.ToString();
        if (!value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var token = value["Bearer ".Length..].Trim();
        return token.Length > 0 && token.Length <= 128 ? token : null;
    }

    public static bool TryParseFilter(string? value, out ScimFilter filter)
    {
        filter = null!;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var match = FilterPattern().Match(value.Trim());
        if (!match.Success) return false;
        var attribute = match.Groups["attribute"].Value.ToLowerInvariant() switch
        {
            "username" => ScimFilterAttribute.UserName,
            "externalid" => ScimFilterAttribute.ExternalId,
            _ => (ScimFilterAttribute?)null,
        };
        if (attribute is null) return false;
        filter = new ScimFilter(attribute.Value, Unescape(match.Groups["value"].Value));
        return true;
    }

    public static (int Offset, int Limit) Page(int? startIndex, int? count, int maxPageSize)
    {
        var start = startIndex is null or < 1 ? 1 : startIndex.Value;
        var size = count is null ? Math.Min(DefaultPageSize, maxPageSize) : Math.Clamp(count.Value, 0, maxPageSize);
        return ((int)Math.Min(start - 1L, int.MaxValue), size);
    }

    public static bool TryParseUserInput(JsonElement root, out ScimUserInput input, out ScimProblem? problem)
    {
        input = null!;
        problem = null;
        if (root.ValueKind != JsonValueKind.Object)
        {
            problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidSyntax, InvalidSyntax);
            return false;
        }
        var userName = ReadString(root, "userName");
        var normalized = NormalizeEmail(userName);
        if (normalized is null)
        {
            problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidEmail, InvalidValue);
            return false;
        }
        var externalId = ReadString(root, "externalId");
        if (externalId is { Length: > MaxExternalId })
        {
            problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, InvalidValue);
            return false;
        }
        var displayName = ReadString(root, "displayName");
        var (givenName, familyName, formattedName) = ReadName(root);
        var name = ComposeDisplayName(displayName, formattedName, givenName, familyName, normalized);
        if (name.Length > MaxDisplayName)
        {
            problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, InvalidValue);
            return false;
        }
        input = new ScimUserInput(normalized, externalId, name);
        return true;
    }

    public static bool TryParseActive(JsonElement root, out bool? active)
    {
        active = null;
        if (!TryGet(root, "active", out var value)) return true;
        active = ReadBoolean(value);
        return active is not null;
    }

    public static bool TryParseCreate(JsonElement root, out ScimUserInput input, out bool active, out ScimProblem? problem)
    {
        active = true;
        if (!TryParseUserInput(root, out input, out problem)) return false;
        if (!TryParseActive(root, out var parsed))
        {
            problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, InvalidValue);
            return false;
        }
        active = parsed ?? true;
        return true;
    }

    public static bool TryParsePatch(JsonElement root, out ScimPatchPlan plan, out ScimProblem? problem)
    {
        plan = new ScimPatchPlan();
        problem = null;
        if (root.ValueKind != JsonValueKind.Object)
        {
            problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidSyntax, InvalidSyntax);
            return false;
        }
        if (!TryGet(root, "schemas", out var schemas) || schemas.ValueKind != JsonValueKind.Array ||
            !schemas.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.GetString() == ScimSchemas.PatchOp))
        {
            problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidSyntax, InvalidSyntax);
            return false;
        }
        if (!TryGet(root, "Operations", out var operations) || operations.ValueKind != JsonValueKind.Array)
        {
            problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidSyntax, InvalidSyntax);
            return false;
        }
        foreach (var operation in operations.EnumerateArray())
        {
            if (operation.ValueKind != JsonValueKind.Object || !TryGet(operation, "op", out var op) || op.ValueKind != JsonValueKind.String)
            {
                problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidSyntax, InvalidSyntax);
                return false;
            }
            var kind = op.GetString()?.ToLowerInvariant();
            if (kind is not ("add" or "replace" or "remove"))
            {
                problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidSyntax, InvalidSyntax);
                return false;
            }
            if (TryGet(operation, "path", out var pathElement) && pathElement.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(pathElement.GetString()))
            {
                if (!ApplyPath(plan, kind, pathElement.GetString()!, operation, out problem)) return false;
                continue;
            }
            if (kind == "remove")
            {
                problem = new(StatusCodes.Status400BadRequest, ScimErrors.NoTarget, NoTarget);
                return false;
            }
            if (!TryGet(operation, "value", out var value) || value.ValueKind != JsonValueKind.Object)
            {
                problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidSyntax, InvalidSyntax);
                return false;
            }
            if (!ApplyObject(plan, value, out problem)) return false;
        }
        return true;
    }

    static bool ApplyPath(ScimPatchPlan plan, string kind, string path, JsonElement operation, out ScimProblem? problem)
    {
        problem = null;
        var normalized = NormalizePath(path);
        if (kind == "remove")
        {
            switch (normalized)
            {
                case "externalid":
                    plan.ExternalIdSet = true;
                    plan.ExternalId = null;
                    return true;
                case "active":
                case "username":
                case "emails":
                    problem = new(StatusCodes.Status400BadRequest, ScimErrors.NoTarget, NoTarget);
                    return false;
                case "displayname":
                case "name.givenname":
                case "name.familyname":
                    return true;
                default:
                    problem = new(StatusCodes.Status400BadRequest, ScimErrors.NoTarget, NoTarget);
                    return false;
            }
        }
        if (!TryGet(operation, "value", out var value))
        {
            problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidSyntax, InvalidSyntax);
            return false;
        }
        switch (normalized)
        {
            case "active":
                if (ReadBoolean(value) is not { } active)
                {
                    problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, InvalidValue);
                    return false;
                }
                plan.ActiveSet = true;
                plan.Active = active;
                return true;
            case "displayname":
            {
                if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 and <= MaxDisplayName } text)
                {
                    problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, InvalidValue);
                    return false;
                }
                plan.DisplayNameSet = true;
                plan.DisplayName = text;
                return true;
            }
            case "name.givenname":
            case "name.familyname":
            {
                if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 and <= MaxDisplayName } namePart)
                {
                    problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, InvalidValue);
                    return false;
                }
                if (normalized == "name.givenname") { plan.GivenNameSet = true; plan.GivenName = namePart; }
                else { plan.FamilyNameSet = true; plan.FamilyName = namePart; }
                return true;
            }
            case "externalid":
                if (value.ValueKind is JsonValueKind.Null)
                {
                    plan.ExternalIdSet = true;
                    plan.ExternalId = null;
                    return true;
                }
                if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: <= MaxExternalId } external)
                {
                    problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, InvalidValue);
                    return false;
                }
                plan.ExternalIdSet = true;
                plan.ExternalId = external;
                return true;
            case "username":
            case "emails":
            {
                if (value.ValueKind != JsonValueKind.String)
                {
                    problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, InvalidValue);
                    return false;
                }
                plan.UserNameSet = true;
                plan.UserName = value.GetString();
                return true;
            }
            default:
                return true;
        }
    }

    static bool ApplyObject(ScimPatchPlan plan, JsonElement value, out ScimProblem? problem)
    {
        problem = null;
        foreach (var property in value.EnumerateObject())
        {
            var name = NormalizePath(property.Name);
            switch (name)
            {
                case "active":
                    if (ReadBoolean(property.Value) is not { } active)
                    {
                        problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, InvalidValue);
                        return false;
                    }
                    plan.ActiveSet = true;
                    plan.Active = active;
                    break;
                case "displayname":
                    if (property.Value.ValueKind != JsonValueKind.String || property.Value.GetString() is not { Length: > 0 and <= MaxDisplayName } text)
                    {
                        problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, InvalidValue);
                        return false;
                    }
                    plan.DisplayNameSet = true;
                    plan.DisplayName = text;
                    break;
                case "name.givenname":
                case "name.familyname":
                case "givenname":
                case "familyname":
                    if (property.Value.ValueKind != JsonValueKind.String || property.Value.GetString() is not { Length: > 0 and <= MaxDisplayName } part)
                    {
                        problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, InvalidValue);
                        return false;
                    }
                    if (name.EndsWith("givenname", StringComparison.Ordinal)) { plan.GivenNameSet = true; plan.GivenName = part; }
                    else { plan.FamilyNameSet = true; plan.FamilyName = part; }
                    break;
                case "externalid":
                    if (property.Value.ValueKind != JsonValueKind.String || property.Value.GetString() is not { Length: <= MaxExternalId } external)
                    {
                        problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, InvalidValue);
                        return false;
                    }
                    plan.ExternalIdSet = true;
                    plan.ExternalId = external;
                    break;
                case "username":
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        problem = new(StatusCodes.Status400BadRequest, ScimErrors.InvalidValue, InvalidValue);
                        return false;
                    }
                    plan.UserNameSet = true;
                    plan.UserName = property.Value.GetString();
                    break;
                case "name":
                    if (property.Value.ValueKind == JsonValueKind.Object && !ApplyObject(plan, property.Value, out problem)) return false;
                    break;
                case "emails":
                    if (property.Value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var email in property.Value.EnumerateArray())
                        {
                            if (email.ValueKind != JsonValueKind.Object) continue;
                            var type = ReadString(email, "type");
                            if (type is not null && !string.Equals(type, "work", StringComparison.OrdinalIgnoreCase)) continue;
                            if (ReadString(email, "value") is not { } address) continue;
                            plan.UserNameSet = true;
                            plan.UserName = address;
                        }
                    }
                    break;
            }
        }
        return true;
    }

    static string NormalizePath(string path)
    {
        var compact = new string([.. path.Where(c => !char.IsWhiteSpace(c))]).ToLowerInvariant();
        return compact.StartsWith("emails[", StringComparison.Ordinal) && compact.EndsWith("].value", StringComparison.Ordinal) ? "emails" : compact;
    }

    public static string ComposeDisplayName(string? displayName, string? formattedName, string? givenName, string? familyName, string email)
    {
        if (!string.IsNullOrWhiteSpace(displayName)) return displayName.Trim();
        if (!string.IsNullOrWhiteSpace(formattedName)) return formattedName.Trim();
        var joined = string.Join(' ', new[] { givenName?.Trim(), familyName?.Trim() }.Where(part => !string.IsNullOrEmpty(part)));
        return joined.Length > 0 ? joined : email.Split('@')[0];
    }

    public static string? NormalizeEmail(string? value)
    {
        var email = value?.Trim().ToLowerInvariant();
        return email is { Length: <= MaxEmail } && email.Length > 0 && email.IndexOf('@') > 0 && email.IndexOf('@') < email.Length - 1
            ? email
            : null;
    }

    public static string DomainOfEmail(string email)
    {
        var at = email.LastIndexOf('@');
        return at >= 0 && at < email.Length - 1 ? email[(at + 1)..] : "";
    }

    public static string? ReadString(JsonElement root, string name) =>
        TryGet(root, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    static (string? GivenName, string? FamilyName, string? Formatted) ReadName(JsonElement root)
    {
        if (!TryGet(root, "name", out var name) || name.ValueKind != JsonValueKind.Object) return (null, null, null);
        return (ReadString(name, "givenName"), ReadString(name, "familyName"), ReadString(name, "formatted"));
    }

    static bool TryGet(JsonElement root, string name, out JsonElement value)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }
        value = default;
        return false;
    }

    static bool? ReadBoolean(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => value.GetString()?.ToLowerInvariant() switch
            {
                "true" => true,
                "false" => false,
                _ => null,
            },
            _ => null,
        };

    static string Unescape(string value)
    {
        var result = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length) i++;
            result.Append(value[i]);
        }
        return result.ToString();
    }

    [GeneratedRegex("^(?<attribute>[A-Za-z][A-Za-z0-9_]*)\\s+eq\\s+\"(?<value>(?:[^\"\\\\]|\\\\.)*)\"$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FilterPattern();
}
