using System.Text;
using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.Destinations;
using ReapDeep.QueryApi.Auth;

namespace ReapDeep.QueryApi.Destinations;

public sealed class DestinationService(
    DestinationRepository repository,
    DestinationsOptions options,
    DestinationTester tester,
    ILogger<DestinationService> log)
{
    readonly SecretBox? _secretBox = string.IsNullOrWhiteSpace(options.EncryptionKey) ? null : new SecretBox(options.EncryptionKey);
    const string WebhookSecretPrefix = "whsec_";
    const int MaxEventNames = 50;
    const int MaxEventNameBytes = 200;

    public async Task<List<DestinationRow>> ListAsync(long projectId, CancellationToken ct) =>
        [.. (await repository.ListAsync(projectId, ct)).Select(ToRow)];

    public async Task<DestinationRow?> GetAsync(long projectId, long id, CancellationToken ct) =>
        await repository.GetAsync(projectId, id, ct) is { } row ? ToRow(row) : null;

    public async Task<DestinationCreateResponse> CreateAsync(ProjectContext project, DestinationBody req, CancellationToken ct)
    {
        var name = Name(req.Name);
        var type = Type(req.Type);
        var eventNames = EventNames(req.EventNames);
        var config = req.Config is { ValueKind: JsonValueKind.Object } value
            ? value
            : throw new ValidationException(DestinationErrors.InvalidConfig("config must be an object"));
        var secrets = DestinationConfigParser.ParseSecrets(req.Secrets);
        if (type == DestinationTypes.Webhook)
            secrets = secrets with { WebhookSecret = WebhookSecretPrefix + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)) };
        secrets = await ValidateAsync(type, config, secrets, isCreate: true, ct);
        Ensure.That(await repository.CountAsync(project.ProjectId, ct) < options.MaxPerProject,
            DestinationErrors.TooMany(options.MaxPerProject));
        var configJson = NormalizeConfig(type, config);
        var encoded = Encrypt(secrets);
        var id = await repository.CreateAsync(project.ProjectId, name, type, DestinationStatuses.Active, configJson, encoded, eventNames,
            project.UserId!.Value, ct);
        var row = await repository.GetAsync(project.ProjectId, id, ct) ?? throw new InvalidOperationException("Destination was not created");
        return new DestinationCreateResponse(ToRow(row), type == DestinationTypes.Webhook ? secrets.WebhookSecret : null);
    }

    public async Task<DestinationRow?> UpdateAsync(ProjectContext project, long id, DestinationBody req, CancellationToken ct)
    {
        if (await repository.GetAsync(project.ProjectId, id, ct) is not { } current) return null;
        if (req.Type is not null && req.Type != current.Type) throw new ValidationException(DestinationErrors.TypeImmutable);
        var name = req.Name is null ? current.Name : Name(req.Name);
        var eventNames = req.EventNames is null ? current.EventNames : EventNames(req.EventNames);
        var currentConfig = JsonDocument.Parse(current.ConfigJson).RootElement;
        var config = req.Config is { ValueKind: JsonValueKind.Object } value ? value : currentConfig;
        var existing = ReadSecrets(current) ?? new DestinationSecrets(null, null, null, null, null, null);
        var patch = DestinationConfigParser.ParseSecrets(req.Secrets);
        var merged = MergeSecrets(current.Type, existing, patch);
        var secrets = await ValidateAsync(current.Type, config, merged, isCreate: false, ct);
        if (current.Type == DestinationTypes.Webhook) secrets = secrets with { WebhookSecret = existing.WebhookSecret };
        await repository.UpdateAsync(project.ProjectId, id, name, NormalizeConfig(current.Type, config), Encrypt(secrets), eventNames, ct);
        return await GetAsync(project.ProjectId, id, ct);
    }

    public async Task<DestinationRow?> SetStatusAsync(ProjectContext project, long id, string status, bool clearFailure, CancellationToken ct)
    {
        if (!await repository.SetStatusAsync(project.ProjectId, id, status, clearFailure, ct)) return null;
        return await GetAsync(project.ProjectId, id, ct);
    }

    public async Task<bool> DeleteAsync(ProjectContext project, long id, CancellationToken ct) =>
        await repository.DeleteAsync(project.ProjectId, id, ct);

    public async Task<DestinationSecretResponse?> RotateSecretAsync(ProjectContext project, long id, CancellationToken ct)
    {
        if (await repository.GetAsync(project.ProjectId, id, ct) is not { } current) return null;
        if (current.Type != DestinationTypes.Webhook) throw new ValidationException(DestinationErrors.RotateWebhookOnly);
        var existing = ReadSecrets(current) ?? new DestinationSecrets(null, null, null, null, null, null);
        var secret = WebhookSecretPrefix + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        var encoded = Encrypt(existing with { WebhookSecret = secret });
        await repository.SetSecretAsync(project.ProjectId, id, encoded, ct);
        return new DestinationSecretResponse(secret);
    }

    public async Task<DestinationTestResponse?> TestAsync(ProjectContext project, long id, CancellationToken ct)
    {
        if (await repository.GetAsync(project.ProjectId, id, ct) is not { } destination) return null;
        if (destination.Type == DestinationTypes.Kafka)
        {
            await repository.RequestTestAsync(project.ProjectId, id, ct);
            return new DestinationTestResponse(false, null, "Test queued");
        }
        var config = JsonDocument.Parse(destination.ConfigJson).RootElement;
        var secrets = ReadSecrets(destination) ?? throw new ValidationException(DestinationErrors.SecretsRequired);
        return await tester.TestAsync(project.ProjectId, destination.Id, destination.Type, config, secrets, ct);
    }

    public async Task<List<DestinationExportRow>?> ListExportsAsync(ProjectContext project, long id, int limit, CancellationToken ct)
    {
        if (await repository.GetAsync(project.ProjectId, id, ct) is null) return null;
        var rows = await repository.ListExportsAsync(project.ProjectId, id, Math.Clamp(limit, 1, 100), ct);
        return [.. rows.Select(r => new DestinationExportRow(DateOnly.FromDateTime(r.Day), r.Status, r.Rows, r.Bytes, r.ObjectKey, r.Attempts,
            r.Error, r.StartedAt, r.FinishedAt))];
    }

    public async Task<DestinationExportAcceptedResponse?> EnqueueExportAsync(ProjectContext project, long id, DateOnly day, CancellationToken ct)
    {
        if (await repository.GetAsync(project.ProjectId, id, ct) is not { } destination) return null;
        if (!DestinationTypes.IsBatch(destination.Type)) throw new ValidationException(DestinationErrors.ExportNotBatch);
        if (day > DateOnly.FromDateTime(DateTime.UtcNow)) throw new ValidationException(DestinationErrors.ExportDayFuture);
        var status = await repository.EnqueueExportAsync(project.ProjectId, id, day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), ct);
        if (status is null) throw new ValidationException(DestinationErrors.ExportNotBatch);
        if (status == DestinationExportStatuses.Running) throw new ValidationException(DestinationErrors.ExportAlreadyRunning);
        return new DestinationExportAcceptedResponse(day, status);
    }

    async Task<DestinationSecrets> ValidateAsync(string type, JsonElement config, DestinationSecrets secrets, bool isCreate, CancellationToken ct)
    {
        try
        {
            return await ValidateCoreAsync(type, config, secrets, isCreate, ct);
        }
        catch (FormatException ex)
        {
            throw new ValidationException(DestinationErrors.InvalidConfig(ex.Message));
        }
    }

    async Task<DestinationSecrets> ValidateCoreAsync(string type, JsonElement config, DestinationSecrets secrets, bool isCreate, CancellationToken ct)
    {
        switch (type)
        {
            case DestinationTypes.Webhook:
            {
                var webhook = DestinationConfigParser.ParseWebhook(config);
                await ValidateWebhookAsync(webhook, ct);
                if (isCreate) Ensure.That(!string.IsNullOrWhiteSpace(secrets.WebhookSecret), DestinationErrors.SecretsRequired);
                return secrets;
            }
            case DestinationTypes.Kafka:
            {
                var kafka = DestinationConfigParser.ParseKafka(config);
                ValidateKafka(kafka, secrets);
                var unavailable = await DestinationKafkaGuard.CheckBootstrapAsync(kafka.BootstrapServers, options.AllowPrivateTargets, ct);
                if (unavailable is not null)
                    throw new ValidationException(unavailable.Contains("private", StringComparison.OrdinalIgnoreCase)
                        ? DestinationErrors.KafkaPrivateAddress(unavailable)
                        : DestinationErrors.InvalidConfig(unavailable));
                return secrets;
            }
            case DestinationTypes.S3:
            {
                var s3 = DestinationConfigParser.ParseS3(config);
                await ValidateS3Async(s3, secrets, options.AllowPrivateTargets, ct);
                return secrets;
            }
            case DestinationTypes.ClickHouse:
            {
                var clickhouse = DestinationConfigParser.ParseClickHouse(config);
                await ValidateClickHouseAsync(clickhouse, secrets, options.AllowPrivateTargets, ct);
                return secrets;
            }
            case DestinationTypes.BigQuery:
            {
                var bigQuery = DestinationConfigParser.ParseBigQuery(config);
                await ValidateBigQueryAsync(bigQuery, secrets, options.AllowPrivateTargets, ct);
                return secrets;
            }
            default:
                throw new ValidationException(DestinationErrors.TypeInvalid);
        }
    }

    async Task ValidateWebhookAsync(WebhookConfig webhook, CancellationToken ct)
    {
        Uri uri;
        try
        {
            uri = WebhookGuard.ParseUrl(webhook.Url, requireHttps: !options.AllowPrivateTargets);
        }
        catch (FormatException ex)
        {
            throw new ValidationException(ex.Message.Contains("https", StringComparison.OrdinalIgnoreCase)
                ? DestinationErrors.WebhookHttpsRequired
                : DestinationErrors.InvalidConfig(ex.Message));
        }
        var guard = await WebhookGuard.ResolveAllowedAsync(uri.Host, options.AllowPrivateTargets, ct);
        if (guard.Status == WebhookGuardStatus.Unresolved) throw new ValidationException(DestinationErrors.WebhookHostUnresolved(uri.Host));
        if (guard.Status == WebhookGuardStatus.Private) throw new ValidationException(DestinationErrors.WebhookPrivateAddress(uri.Host));
    }

    static void ValidateKafka(KafkaConfig kafka, DestinationSecrets secrets)
    {
        Ensure.That(!string.IsNullOrWhiteSpace(kafka.BootstrapServers), DestinationErrors.KafkaBootstrapRequired);
        Ensure.That(!string.IsNullOrWhiteSpace(kafka.Topic), DestinationErrors.KafkaTopicRequired);
        Ensure.That(kafka.SecurityProtocol is "PLAINTEXT" or "SSL" or "SASL_PLAINTEXT" or "SASL_SSL", DestinationErrors.KafkaProtocolInvalid);
        if (kafka.SecurityProtocol is "SASL_PLAINTEXT" or "SASL_SSL")
        {
            Ensure.That(kafka.SaslMechanism is "PLAIN" or "SCRAM-SHA-256" or "SCRAM-SHA-512", DestinationErrors.KafkaSaslMechanismInvalid);
            Ensure.That(!string.IsNullOrWhiteSpace(secrets.SaslUsername) && !string.IsNullOrWhiteSpace(secrets.SaslPassword),
                DestinationErrors.KafkaSaslCredentialsRequired);
        }
    }

    public static async Task ValidateS3Async(S3Config s3, DestinationSecrets secrets, bool allowPrivateTargets, CancellationToken ct)
    {
        Ensure.That(!string.IsNullOrWhiteSpace(s3.Bucket), DestinationErrors.S3BucketRequired);
        Ensure.That(!string.IsNullOrWhiteSpace(s3.Region), DestinationErrors.S3RegionRequired);
        Ensure.That(s3.BackfillDays is >= 0 and <= 30, DestinationErrors.S3BackfillRange);
        if (!string.IsNullOrWhiteSpace(s3.Endpoint))
        {
            if (!Uri.TryCreate(s3.Endpoint, UriKind.Absolute, out var endpoint) || endpoint.Scheme is not ("http" or "https"))
                throw new ValidationException(DestinationErrors.S3EndpointInvalid);
            if (endpoint.Scheme == "http" && !allowPrivateTargets)
                throw new ValidationException(DestinationErrors.S3HttpsRequired);
            if (!allowPrivateTargets)
            {
                var guard = await WebhookGuard.ResolveAllowedAsync(endpoint.Host, allowPrivate: false, ct);
                if (guard.Status == WebhookGuardStatus.Private) throw new ValidationException(DestinationErrors.S3PrivateAddress(endpoint.Host));
                if (guard.Status != WebhookGuardStatus.Allowed) throw new ValidationException(DestinationErrors.S3EndpointUnresolved(endpoint.Host));
            }
        }
        Ensure.That(!string.IsNullOrWhiteSpace(secrets.AccessKey) && !string.IsNullOrWhiteSpace(secrets.SecretKey),
            DestinationErrors.S3CredentialsRequired);
    }

    public static async Task ValidateClickHouseAsync(ClickHouseConfig config, DestinationSecrets secrets, bool allowPrivateTargets, CancellationToken ct)
    {
        Uri uri;
        try
        {
            uri = WebhookGuard.ParseUrl(config.Url, requireHttps: !allowPrivateTargets, "url");
        }
        catch (FormatException ex)
        {
            throw new ValidationException(ex.Message.Contains("https", StringComparison.OrdinalIgnoreCase)
                ? DestinationErrors.InvalidConfig("url must use https")
                : DestinationErrors.ClickHouseUrlInvalid);
        }
        if (uri.AbsolutePath is not ("/" or "") || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ValidationException(DestinationErrors.ClickHouseUrlInvalid);
        Ensure.That(ClickHouseSql.IsIdentifier(config.Database), DestinationErrors.ClickHouseDatabaseInvalid);
        Ensure.That(BigQueryTables.IsTablePrefix(config.TablePrefix), DestinationErrors.ClickHouseTablePrefixInvalid);
        Ensure.That(config.BackfillDays is >= 0 and <= 30, DestinationErrors.S3BackfillRange);
        var guard = await WebhookGuard.ResolveAllowedAsync(uri.Host, allowPrivateTargets, ct);
        if (guard.Status == WebhookGuardStatus.Private) throw new ValidationException(DestinationErrors.ClickHousePrivateAddress);
        if (guard.Status != WebhookGuardStatus.Allowed) throw new ValidationException(DestinationErrors.ClickHouseEndpointUnresolved);
        Ensure.That(!string.IsNullOrWhiteSpace(secrets.ClickHouseUsername) && !string.IsNullOrWhiteSpace(secrets.ClickHousePassword),
            DestinationErrors.ClickHouseCredentialsRequired);
    }

    public static async Task ValidateBigQueryAsync(BigQueryConfig config, DestinationSecrets secrets, bool allowPrivateTargets, CancellationToken ct)
    {
        Ensure.That(BigQueryTables.IsProject(config.ProjectId), DestinationErrors.BigQueryProjectInvalid);
        Ensure.That(BigQueryTables.IsDataset(config.Dataset), DestinationErrors.BigQueryDatasetInvalid);
        Ensure.That(BigQueryTables.IsTablePrefix(config.TablePrefix), DestinationErrors.BigQueryTablePrefixInvalid);
        Ensure.That(config.BackfillDays is >= 0 and <= 30, DestinationErrors.S3BackfillRange);
        if (!string.IsNullOrWhiteSpace(config.Endpoint))
        {
            Uri endpoint;
            try
            {
                endpoint = WebhookGuard.ParseUrl(config.Endpoint, requireHttps: !allowPrivateTargets, "endpoint");
            }
            catch (FormatException ex)
            {
                throw new ValidationException(ex.Message.Contains("https", StringComparison.OrdinalIgnoreCase)
                    ? DestinationErrors.InvalidConfig("endpoint must use https")
                    : DestinationErrors.BigQueryEndpointInvalid);
            }
            var guard = await WebhookGuard.ResolveAllowedAsync(endpoint.Host, allowPrivateTargets, ct);
            if (guard.Status == WebhookGuardStatus.Private) throw new ValidationException(DestinationErrors.BigQueryPrivateAddress);
            if (guard.Status != WebhookGuardStatus.Allowed) throw new ValidationException(DestinationErrors.BigQueryEndpointUnresolved);
        }
        if (string.IsNullOrWhiteSpace(secrets.ServiceAccountJson))
        {
            Ensure.That(!string.IsNullOrWhiteSpace(config.Endpoint), DestinationErrors.BigQueryServiceAccountRequired);
            return;
        }
        try
        {
            var key = GoogleServiceAccountToken.Parse(secrets.ServiceAccountJson);
            using var token = new GoogleServiceAccountToken(key, TimeSpan.FromSeconds(5));
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException)
        {
            throw new ValidationException(DestinationErrors.BigQueryServiceAccountInvalid);
        }
    }

    static DestinationSecrets MergeSecrets(string type, DestinationSecrets existing, DestinationSecrets patch) =>
        type == DestinationTypes.Webhook
            ? existing with
            {
                SaslUsername = patch.SaslUsername ?? existing.SaslUsername,
                SaslPassword = patch.SaslPassword ?? existing.SaslPassword,
                CaPem = patch.CaPem ?? existing.CaPem,
                AccessKey = patch.AccessKey ?? existing.AccessKey,
                SecretKey = patch.SecretKey ?? existing.SecretKey,
            }
            : existing.Merge(patch);

    static string Name(string? value)
    {
        var name = value?.Trim();
        Ensure.That(!string.IsNullOrWhiteSpace(name) && name.Length <= 200, DestinationErrors.NameRequired);
        return name!;
    }

    static string Type(string? value) =>
        value is not null && DestinationTypes.All.Contains(value) ? value : throw new ValidationException(DestinationErrors.TypeInvalid);

    static string[]? EventNames(List<string>? values)
    {
        if (values is null || values.Count == 0) return null;
        Ensure.That(values.Count <= MaxEventNames, DestinationErrors.TooManyEventNames(MaxEventNames));
        var names = new List<string>();
        foreach (var value in values)
        {
            var name = value?.Trim();
            Ensure.That(!string.IsNullOrWhiteSpace(name) && Encoding.UTF8.GetByteCount(name) <= MaxEventNameBytes,
                DestinationErrors.EventNameInvalid(name));
            if (!names.Contains(name!, StringComparer.Ordinal)) names.Add(name!);
        }
        return [.. names];
    }

    static string NormalizeConfig(string type, JsonElement config) =>
        type switch
        {
            DestinationTypes.Webhook => JsonSerializer.Serialize(DestinationConfigParser.ParseWebhook(config), DestinationJsonContext.Default.WebhookConfig),
            DestinationTypes.Kafka => JsonSerializer.Serialize(DestinationConfigParser.ParseKafka(config), DestinationJsonContext.Default.KafkaConfig),
            DestinationTypes.S3 => JsonSerializer.Serialize(DestinationConfigParser.ParseS3(config), DestinationJsonContext.Default.S3Config),
            DestinationTypes.ClickHouse => JsonSerializer.Serialize(DestinationConfigParser.ParseClickHouse(config), DestinationJsonContext.Default.ClickHouseConfig),
            DestinationTypes.BigQuery => JsonSerializer.Serialize(DestinationConfigParser.ParseBigQuery(config), DestinationJsonContext.Default.BigQueryConfig),
            _ => throw new ValidationException(DestinationErrors.TypeInvalid),
        };

    string Encrypt(DestinationSecrets secrets)
    {
        if (_secretBox is null) throw new ApiException(DestinationErrors.EncryptionNotConfigured);
        return _secretBox.Encrypt(JsonSerializer.Serialize(secrets, DestinationJsonContext.Default.DestinationSecrets));
    }

    DestinationSecrets? ReadSecrets(DestinationRepository.DestinationRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.SecretCiphertext)) return null;
        try
        {
            if (_secretBox is null) return null;
            var json = _secretBox.Decrypt(record.SecretCiphertext);
            return JsonSerializer.Deserialize(json, DestinationJsonContext.Default.DestinationSecrets);
        }
        catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException or JsonException)
        {
            log.LogWarning(ex, "Destination {Destination}: secrets could not be decrypted", record.Id);
            return null;
        }
    }

    DestinationRow ToRow(DestinationRepository.DestinationRecord record)
    {
        var config = JsonDocument.Parse(record.ConfigJson).RootElement.Clone();
        var secrets = ReadSecrets(record);
        return new DestinationRow(record.Id, record.Name, record.Type, record.Status, record.EventNames?.ToList(), config,
            !string.IsNullOrWhiteSpace(secrets?.WebhookSecret),
            !string.IsNullOrWhiteSpace(secrets?.SaslUsername),
            !string.IsNullOrWhiteSpace(secrets?.SaslPassword),
            !string.IsNullOrWhiteSpace(secrets?.CaPem),
            !string.IsNullOrWhiteSpace(secrets?.AccessKey),
            !string.IsNullOrWhiteSpace(secrets?.SecretKey),
            !string.IsNullOrWhiteSpace(secrets?.ClickHouseUsername),
            !string.IsNullOrWhiteSpace(secrets?.ClickHousePassword),
            !string.IsNullOrWhiteSpace(secrets?.ServiceAccountJson),
            record.LastError, record.LastErrorAt, record.LastDeliveredAt, record.DeliveredEvents, record.FailingSince,
            record.LastTestResult, record.LastTestAt, record.CreatedBy, record.CreatedAt, record.UpdatedAt);
    }
}
