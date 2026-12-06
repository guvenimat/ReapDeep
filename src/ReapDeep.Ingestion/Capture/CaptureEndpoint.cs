using System.Net;
using Microsoft.AspNetCore.Http.Features;
using System.Text;
using System.Text.Json;
using ReapDeep.Analytics;
using ReapDeep.Ingestion.Definitions;
using ReapDeep.Ingestion.Geo;
using ReapDeep.Ingestion.Infrastructure;
using ReapDeep.Ingestion.Kafka;
using ReapDeep.Ingestion.Privacy;
using ReapDeep.Ingestion.Projects;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.Ingestion.Capture;

public static class CaptureEndpoint
{
    const int MaxBatchSize = 1000;
    public const int MaxServerBatchSize = 5000;
    const long MaxServerBodyBytes = 10 * 1024 * 1024;
    public const int MaxEventIdBytes = 64;
    public const string IpProperty = "$ip";
    const string BearerPrefix = "Bearer ";

    public static void MapCapture(this IEndpointRouteBuilder app)
    {
        app.MapGet("/healthz", (ProjectCache projects) => projects.IsLoaded
            ? Results.Text("ok")
            : Error(StatusCodes.Status503ServiceUnavailable, IngestionErrors.NotLoaded));
        app.MapPost("/capture", Capture);
        app.MapPost("/batch", Batch);
    }

    static async Task<IResult> Capture(HttpContext ctx, ProjectCache projects, IGeoLookup geo, DefinitionTracker definitions, SensitiveDataTracker sensitive,
        EventProducer producer, EventDeduplicator dedup, IngestionQuota quota, RegionOptions regions, ILoggerFactory loggers)
    {
        try
        {
            return await CaptureCore(ctx, projects, geo, definitions, sensitive, producer, dedup, quota, regions, loggers);
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
    }

    static async Task<IResult> CaptureCore(HttpContext ctx, ProjectCache projects, IGeoLookup geo, DefinitionTracker definitions, SensitiveDataTracker sensitive,
        EventProducer producer, EventDeduplicator dedup, IngestionQuota quota, RegionOptions regions, ILoggerFactory loggers)
    {
        if (await ReadAsync(ctx) is not { } req) return Error(StatusCodes.Status400BadRequest, IngestionErrors.InvalidJson);
        if (req.Batch is not { Count: > 0 } batch || string.IsNullOrEmpty(req.ApiKey)) return Error(StatusCodes.Status400BadRequest, IngestionErrors.ApiKeyAndBatchRequired);
        if (batch.Count > MaxBatchSize) return Error(StatusCodes.Status400BadRequest, IngestionErrors.BatchTooLarge(MaxBatchSize));

        if (!projects.IsLoaded) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (!projects.TryGetProject(req.ApiKey, out var project)) return Results.Unauthorized();
        if (RegionGuard.IsMisdirected(project.DataRegion, regions.Current))
            return RegionResponses.Misdirected(project.DataRegion, regions.Host(project.DataRegion));

        var now = DateTime.UtcNow;
        var timestamps = EventTimestamps.For(now, req.SentAt);
        var remoteIp = ctx.Connection.RemoteIpAddress;
        var ip = IpAnonymizer.Format(remoteIp, project.AnonymizeIp);
        var ua = UserAgentParser.Parse(ctx.Request.Headers.UserAgent);
        string? lookedUpCountry = null;
        var hasLookedUp = false;

        var valid = new List<Accepted>(batch.Count);
        var dropped = 0;
        foreach (var e in batch)
        {
            if (DropsAutocapture(e, project.AutocaptureEnabled))
            {
                dropped++;
                continue;
            }
            if (!IsValid(e) || timestamps.Resolve(e.Timestamp, project.RetentionDays) is not { } ts) continue;
            var country = CountryCodes.FromProperties(e.Properties);
            if (country is null)
            {
                if (!hasLookedUp)
                {
                    lookedUpCountry = remoteIp is null ? null : CountryCodes.Normalize(geo.Country(remoteIp));
                    hasLookedUp = true;
                }
                country = lookedUpCountry;
            }
            valid.Add(new Accepted(GroupProperties.Normalize(EnrichCountry(e, country)), ts, ClientEventId(e.EventId), ip));
        }
        return (await IngestAsync(ctx, project, valid, batch.Count - dropped, now, ua, definitions, sensitive, producer, dedup, quota, loggers)).Result;
    }

    static async Task<IResult> Batch(HttpContext ctx, ProjectCache projects, IGeoLookup geo, DefinitionTracker definitions, SensitiveDataTracker sensitive,
        EventProducer producer, EventDeduplicator dedup, IngestionQuota quota, IdempotencyRepository requests, IngestionOptions options, RegionOptions regions,
        ILoggerFactory loggers)
    {
        try
        {
            return await BatchCore(ctx, projects, geo, definitions, sensitive, producer, dedup, quota, requests, options, regions, loggers);
        }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
    }

    static async Task<IResult> BatchCore(HttpContext ctx, ProjectCache projects, IGeoLookup geo, DefinitionTracker definitions, SensitiveDataTracker sensitive,
        EventProducer producer, EventDeduplicator dedup, IngestionQuota quota, IdempotencyRepository requests, IngestionOptions options, RegionOptions regions,
        ILoggerFactory loggers)
    {
        if (!projects.IsLoaded) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (ctx.Request.Headers.Origin.Count > 0)
            return Error(StatusCodes.Status403Forbidden, IngestionErrors.ServerKeyFromBrowser);
        if (ServerKey(ctx.Request) is not { } key || !projects.TryGetProjectBySecret(key, out var project))
            return Error(StatusCodes.Status401Unauthorized, IngestionErrors.ServerKeyRequired);
        if (RegionGuard.IsMisdirected(project.DataRegion, regions.Current))
            return RegionResponses.Misdirected(project.DataRegion, regions.Host(project.DataRegion));
        if (!IdempotencyKey.TryParse(ctx.Request.Headers[IdempotencyKey.Header].FirstOrDefault(), out var idempotencyKey))
            return Error(StatusCodes.Status400BadRequest, IngestionErrors.InvalidIdempotencyKey);
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxServerBodyBytes;
        if (await ReadAsync(ctx) is not { } req) return Error(StatusCodes.Status400BadRequest, IngestionErrors.InvalidJson);
        if (req.Batch is not { Count: > 0 } batch) return Error(StatusCodes.Status400BadRequest, IngestionErrors.BatchRequired);
        if (batch.Count > MaxServerBatchSize) return Error(StatusCodes.Status400BadRequest, IngestionErrors.BatchTooLarge(MaxServerBatchSize));

        var now = DateTime.UtcNow;
        var valid = new List<Accepted>(batch.Count);
        var dropped = 0;
        foreach (var e in batch)
        {
            if (DropsAutocapture(e, project.AutocaptureEnabled))
            {
                dropped++;
                continue;
            }
            if (!IsValid(e) || ServerTimestamp(e.Timestamp, now, project.RetentionDays) is not { } ts) continue;
            var (address, storedIp) = TakeIp(e.Properties, project.AnonymizeIp);
            var country = CountryCodes.FromProperties(e.Properties) ??
                          (address is null ? null : CountryCodes.Normalize(geo.Country(address)));
            valid.Add(new Accepted(GroupProperties.Normalize(EnrichCountry(e, country)), ts, ClientEventId(e.EventId), storedIp));
        }
        if (idempotencyKey is null) return (await IngestAsync(ctx, project, valid, batch.Count - dropped, now, default, definitions, sensitive, producer, dedup, quota, loggers)).Result;

        var claim = await requests.ClaimAsync(project.Id, idempotencyKey, options.IdempotencyPendingTimeout, ctx.RequestAborted);
        if (claim.State == ClaimState.Done)
        {
            ctx.Response.Headers[IdempotencyKey.ReplayHeader] = "true";
            return Results.Json(claim.Response!, AppJsonContext.Default.CaptureResponse, statusCode: StatusCodes.Status202Accepted);
        }
        if (claim.State == ClaimState.InProgress)
        {
            ctx.Response.Headers.RetryAfter = "1";
            return Error(StatusCodes.Status409Conflict, IngestionErrors.RequestInProgress);
        }
        (IResult Result, CaptureResponse? Response) outcome;
        try
        {
            outcome = await IngestAsync(ctx, project, valid, batch.Count - dropped, now, default, definitions, sensitive, producer, dedup, quota, loggers);
        }
        catch
        {
            await requests.ReleaseAsync(project.Id, idempotencyKey, CancellationToken.None);
            throw;
        }
        if (outcome.Response is { } response) await requests.CompleteAsync(project.Id, idempotencyKey, response, CancellationToken.None);
        else await requests.ReleaseAsync(project.Id, idempotencyKey, CancellationToken.None);
        return outcome.Result;
    }

    readonly record struct Accepted(CaptureEvent Event, DateTime Timestamp, string? ClientId, string? Ip);

    static IResult Error(int status, ApiError error) => Results.Json(ErrorResponse.From(error), AppJsonContext.Default.ErrorResponse, statusCode: status);

    static async Task<(IResult Result, CaptureResponse? Response)> IngestAsync(HttpContext ctx, ProjectSettings project, List<Accepted> valid, int received, DateTime now,
        UserAgentParser.Result ua, DefinitionTracker definitions, SensitiveDataTracker sensitive, EventProducer producer, EventDeduplicator dedup, IngestionQuota quota,
        ILoggerFactory loggers)
    {
        var projectId = project.Id;
        if (!await quota.TryReserveAsync(projectId, project.EventsPerSecond, valid.Count))
        {
            IngestionMetrics.Throttled.Add(valid.Count, new KeyValuePair<string, object?>("project_id", projectId));
            ctx.Response.Headers.RetryAfter = "1";
            return (Error(StatusCodes.Status429TooManyRequests, IngestionErrors.QuotaExceeded), null);
        }

        var fresh = await dedup.ClaimAsync(projectId, valid.Select(v => v.ClientId).ToList());

        var deliveries = new List<(Task Delivery, string? ClientId)>(valid.Count);
        var accepted = new List<CaptureEvent>(valid.Count);
        var duplicates = 0;
        for (var i = 0; i < valid.Count; i++)
        {
            var (e, ts, clientId, ip) = valid[i];
            if (!fresh[i])
            {
                duplicates++;
                continue;
            }
            var value = EventMessage.Build(projectId, e.Event!, e.DistinctId!, clientId ?? Guid.CreateVersion7().ToString(), ts, now, ip, ua, e.Properties);
            deliveries.Add((producer.ProduceAsync(EventProducer.Key(projectId, e.DistinctId!), value), clientId));
            accepted.Add(e);
        }

        try
        {
            await Task.WhenAll(deliveries.Select(d => d.Delivery));
        }
        catch (Exception ex) when (EventProducer.IsDeliveryFailure(ex))
        {
            await dedup.ReleaseAsync(projectId, FailedClaims(deliveries));
            IngestionMetrics.KafkaFailures.Add(1);
            loggers.CreateLogger(typeof(CaptureEndpoint).FullName!).LogError(ex, "Failed to write to Kafka");
            return (Results.StatusCode(StatusCodes.Status503ServiceUnavailable), null);
        }

        foreach (var e in accepted)
        {
            definitions.Observe(projectId, e.Event!, e.Properties);
            if (project.SensitiveDataScan) sensitive.Observe(projectId, e.Event!, e.Properties);
        }
        var tag = new KeyValuePair<string, object?>("project_id", projectId);
        IngestionMetrics.Accepted.Add(accepted.Count, tag);
        if (duplicates > 0) IngestionMetrics.Duplicates.Add(duplicates, tag);
        if (received > valid.Count) IngestionMetrics.Rejected.Add(received - valid.Count, tag);
        var result = new CaptureResponse(accepted.Count + duplicates, received - valid.Count, duplicates);
        return (Results.Json(result, AppJsonContext.Default.CaptureResponse, statusCode: StatusCodes.Status202Accepted), result);
    }

    public static string? ServerKey(HttpRequest req)
    {
        var header = req.Headers.Authorization.ToString();
        return header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase) && header.Length > BearerPrefix.Length
            ? header[BearerPrefix.Length..].Trim()
            : null;
    }

    public static DateTime? ServerTimestamp(DateTimeOffset? timestamp, DateTime now, int retentionDays = DataRetention.MaxDays)
    {
        if (timestamp is not { } t) return now;
        var ts = t.UtcDateTime;
        return ts > now + EventTimestamps.MaxFuture || ts < now - EventTimestamps.MaxAgeFor(retentionDays) ? null : ts;
    }

    public static (IPAddress? Address, string? Stored) TakeIp(Dictionary<string, JsonElement>? properties, bool anonymize)
    {
        if (properties is null || !properties.Remove(IpProperty, out var value)) return (null, null);
        return value.ValueKind == JsonValueKind.String && IPAddress.TryParse(value.GetString(), out var address)
            ? (address, IpAnonymizer.Format(address, anonymize))
            : (null, null);
    }

    public static string? EventIp(Dictionary<string, JsonElement>? properties, bool anonymize) => TakeIp(properties, anonymize).Stored;

    public static CaptureEvent EnrichCountry(CaptureEvent e, string? country)
    {
        var normalized = CountryCodes.Normalize(country);
        var props = e.Properties;
        if (normalized is null)
        {
            if (props is null || !props.ContainsKey(CountryCodes.Property)) return e;
            var without = new Dictionary<string, JsonElement>(props);
            without.Remove(CountryCodes.Property);
            return e with { Properties = without };
        }

        if (props is null)
            return e with { Properties = new Dictionary<string, JsonElement> { [CountryCodes.Property] = CountryCodes.Element(normalized) } };
        if (props.TryGetValue(CountryCodes.Property, out var existing) && existing.ValueKind == JsonValueKind.String && existing.GetString() == normalized)
            return e;
        var updated = new Dictionary<string, JsonElement>(props) { [CountryCodes.Property] = CountryCodes.Element(normalized) };
        return e with { Properties = updated };
    }

    public static string? ClientEventId(string? eventId) =>
        eventId is { Length: > 0 } id && Encoding.UTF8.GetByteCount(id) <= MaxEventIdBytes ? id : null;

    public static List<string> FailedClaims(IEnumerable<(Task Delivery, string? ClientId)> deliveries) =>
        deliveries.Where(d => d.ClientId is not null && !d.Delivery.IsCompletedSuccessfully).Select(d => d.ClientId!).ToList();

    static async Task<CaptureRequest?> ReadAsync(HttpContext ctx)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync(ctx.Request.Body, AppJsonContext.Default.CaptureRequest, ctx.RequestAborted);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static bool DropsAutocapture(CaptureEvent e, bool enabled) =>
        !enabled && e.Event is "$autocapture" or "$rageclick";

    static bool IsValid(CaptureEvent e) =>
        !string.IsNullOrEmpty(e.Event) && !string.IsNullOrEmpty(e.DistinctId) &&
        Encoding.UTF8.GetByteCount(e.Event) <= EventMessage.MaxIdBytes &&
        Encoding.UTF8.GetByteCount(e.DistinctId) <= EventMessage.MaxIdBytes;
}
