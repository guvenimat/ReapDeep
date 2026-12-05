using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ReapDeep.Destinations;

public sealed class DestinationsOptions
{
    public const string Section = "Destinations";

    public bool Enabled { get; set; }
    [Range(1, 300)] public int ReconcileSeconds { get; set; }
    [Range(1, 200)] public int MaxStreamingDestinations { get; set; }
    [Range(1, 50)] public int MaxPerProject { get; set; }
    [Range(1, 10_000)] public int WebhookBatchEvents { get; set; }
    [Range(1, 20_000_000)] public int WebhookBatchBytes { get; set; }
    [Range(1, 300)] public int WebhookFlushSeconds { get; set; }
    [Range(1, 120)] public int WebhookTimeoutSeconds { get; set; }
    [Range(1, 3600)] public int RetryMaxSeconds { get; set; }
    [Range(1, 1440)] public int FailurePauseMinutes { get; set; }
    public bool AllowPrivateTargets { get; set; }
    [Range(0, 1440)] public int ExportGraceMinutes { get; set; }
    [Range(100, 200_000)] public int ExportPageRows { get; set; }
    [Range(1, 3600)] public int ExportPollSeconds { get; set; }
    [Range(1, 1440)] public int ExportLeaseMinutes { get; set; }
    [Range(1, 20)] public int ExportMaxAttempts { get; set; }
    [Range(1, 168)] public int WarehousePersonsSyncHours { get; set; }
    [Range(100, 100_000)] public int WarehousePersonPageRows { get; set; }
    [Range(1, 30)] public int WarehouseJobPollSeconds { get; set; }
    [Range(30, 3600)] public int WarehouseJobTimeoutSeconds { get; set; }
    [Range(5, 600)] public int WarehouseHttpTimeoutSeconds { get; set; }
    public string ExportFormat { get; set; } = "ndjson.gz";
    public string EncryptionKey { get; set; } = "";

    public TimeSpan ReconcileInterval => TimeSpan.FromSeconds(ReconcileSeconds);
    public TimeSpan WebhookTimeout => TimeSpan.FromSeconds(WebhookTimeoutSeconds);
    public TimeSpan ExportLease => TimeSpan.FromMinutes(ExportLeaseMinutes);
}

public sealed class DestinationsOptionsValidator : IValidateOptions<DestinationsOptions>
{
    public ValidateOptionsResult Validate(string? name, DestinationsOptions options)
    {
        var failures = new List<string>();
        if (options.ExportFormat is not "ndjson.gz")
            failures.Add("Destinations:ExportFormat must be ndjson.gz");
        if (options.Enabled || !string.IsNullOrWhiteSpace(options.EncryptionKey))
        {
            try
            {
                if (SecretBox.ParseKey(options.EncryptionKey).Length != 32)
                    failures.Add("Destinations:EncryptionKey must be a base64 32-byte key");
            }
            catch (FormatException ex)
            {
                failures.Add($"Destinations:EncryptionKey: {ex.Message}");
            }
        }
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
