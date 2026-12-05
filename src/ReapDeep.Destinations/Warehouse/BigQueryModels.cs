namespace ReapDeep.Destinations;

public sealed record BigQueryDataset(string? Id, string? Location);

public sealed record BigQueryTableReference(string ProjectId, string DatasetId, string TableId);

public sealed record BigQuerySchema(List<BigQueryField> Fields);

public sealed record BigQueryField(string Name, string Type, string? Mode);

public sealed record BigQueryTimePartitioning(string Type, string Field);

public sealed record BigQueryClustering(List<string> Fields);

public sealed record BigQueryTable(
    string? Kind,
    BigQueryTableReference TableReference,
    BigQuerySchema? Schema,
    BigQueryTimePartitioning? TimePartitioning,
    BigQueryClustering? Clustering);

public sealed record BigQueryJobReference(string ProjectId, string JobId, string? Location);

public sealed record BigQueryQueryConfiguration(string Query, bool UseLegacySql, List<BigQueryQueryParameter>? QueryParameters);

public sealed record BigQueryLoadConfiguration(
    BigQueryTableReference DestinationTable,
    string SourceFormat,
    string WriteDisposition,
    string CreateDisposition,
    BigQuerySchema Schema);

public sealed record BigQueryJobConfiguration(BigQueryQueryConfiguration? Query, BigQueryLoadConfiguration? Load);

public sealed record BigQueryJobStatus(string? State, BigQueryError? ErrorResult, List<BigQueryError>? Errors);

public sealed record BigQueryJob(BigQueryJobReference? JobReference, BigQueryJobConfiguration? Configuration, BigQueryJobStatus? Status);

public sealed record BigQueryError(string? Reason, string? Message);

public sealed record BigQueryQueryParameter(string Name, BigQueryParameterType ParameterType, BigQueryParameterValue ParameterValue);

public sealed record BigQueryParameterType(string Type);

public sealed record BigQueryParameterValue(string Value);

public sealed record BigQueryTokenResponse(
    [property: System.Text.Json.Serialization.JsonPropertyName("access_token")] string AccessToken,
    [property: System.Text.Json.Serialization.JsonPropertyName("token_type")] string TokenType,
    [property: System.Text.Json.Serialization.JsonPropertyName("expires_in")] int ExpiresIn);

public sealed record BigQueryErrorResponse(BigQueryErrorBody? Error);

public sealed record BigQueryErrorBody(int Code, string Message, List<BigQueryError>? Errors);

public sealed record BigQueryTableDefinition(
    string TableId,
    BigQuerySchema Schema,
    BigQueryTimePartitioning? TimePartitioning = null,
    BigQueryClustering? Clustering = null);
