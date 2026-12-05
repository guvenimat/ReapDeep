using System.Text.Json.Serialization;

namespace ReapDeep.Destinations;

public sealed record ServiceAccountKey(
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("project_id")] string? ProjectId,
    [property: JsonPropertyName("private_key_id")] string? PrivateKeyId,
    [property: JsonPropertyName("private_key")] string? PrivateKey,
    [property: JsonPropertyName("client_email")] string? ClientEmail,
    [property: JsonPropertyName("token_uri")] string? TokenUri);
