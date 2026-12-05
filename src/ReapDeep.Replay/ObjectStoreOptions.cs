using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.Replay;

public sealed class ObjectStoreOptions
{
    public const string Section = "ObjectStore";

    public string Endpoint { get; set; } = "";
    public string Bucket { get; set; } = "";
    public string AccessKey { get; set; } = "";
    public string SecretKey { get; set; } = "";
    public string Region { get; set; } = "";
    public bool UseTls { get; set; }
    public bool ForcePathStyle { get; set; }
    [Range(1, 300)] public int TimeoutSeconds { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Endpoint);

    public static ObjectStoreOptions FromEnvironment(Func<string, string?> get) => new()
    {
        Endpoint = get("ObjectStore:Endpoint") ?? "",
        Bucket = get("ObjectStore:Bucket") ?? "",
        AccessKey = get("ObjectStore:AccessKey") ?? "",
        SecretKey = get("ObjectStore:SecretKey") ?? "",
        Region = get("ObjectStore:Region") ?? "",
        UseTls = bool.TryParse(get("ObjectStore:UseTls"), out var tls) && tls,
        ForcePathStyle = bool.TryParse(get("ObjectStore:ForcePathStyle"), out var path) && path,
        TimeoutSeconds = int.TryParse(get("ObjectStore:TimeoutSeconds"), out var timeout) ? timeout : 0,
    };
}

public sealed class ObjectStoreOptionsValidator : IValidateOptions<ObjectStoreOptions>
{
    public ValidateOptionsResult Validate(string? name, ObjectStoreOptions options)
    {
        if (!options.IsConfigured) return ValidateOptionsResult.Success;
        var failures = new List<string>();
        if (!Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            failures.Add("ObjectStore:Endpoint must be an absolute http or https URL");
        if (string.IsNullOrWhiteSpace(options.Bucket)) failures.Add("ObjectStore:Bucket is required");
        if (string.IsNullOrWhiteSpace(options.AccessKey)) failures.Add("ObjectStore:AccessKey is required");
        if (string.IsNullOrWhiteSpace(options.SecretKey)) failures.Add("ObjectStore:SecretKey is required");
        if (string.IsNullOrWhiteSpace(options.Region)) failures.Add("ObjectStore:Region is required");
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
