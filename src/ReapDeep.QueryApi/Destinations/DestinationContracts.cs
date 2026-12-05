using System.Text.Json;

namespace ReapDeep.QueryApi.Destinations;

public sealed record DestinationBody(string? Name, string? Type, List<string>? EventNames, JsonElement? Config, JsonElement? Secrets);

public sealed record DestinationRow(
    long Id,
    string Name,
    string Type,
    string Status,
    List<string>? EventNames,
    JsonElement Config,
    bool HasWebhookSecret,
    bool HasSaslUsername,
    bool HasSaslPassword,
    bool HasCaPem,
    bool HasAccessKey,
    bool HasSecretKey,
    bool HasClickhouseUsername,
    bool HasClickhousePassword,
    bool HasServiceAccountJson,
    string? LastError,
    DateTime? LastErrorAt,
    DateTime? LastDeliveredAt,
    long DeliveredEvents,
    DateTime? FailingSince,
    string? LastTestResult,
    DateTime? LastTestAt,
    string? CreatedBy,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public sealed record DestinationsResponse(List<DestinationRow> Destinations);

public sealed record DestinationCreateResponse(DestinationRow Destination, string? WebhookSecret);

public sealed record DestinationSecretResponse(string WebhookSecret);

public sealed record DestinationTestResponse(bool Delivered, int? ResponseStatus, string? Error);

public sealed record DestinationExportRow(
    DateOnly Day,
    string Status,
    long Rows,
    long Bytes,
    string? ObjectKey,
    int Attempts,
    string? Error,
    DateTime? StartedAt,
    DateTime? FinishedAt);

public sealed record DestinationExportsResponse(List<DestinationExportRow> Exports);

public sealed record DestinationExportAcceptedResponse(DateOnly Day, string Status);
