using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ReapDeep.Ingestion.Capture;
using ReapDeep.Ingestion.Infrastructure;
using ReapDeep.Ingestion.Projects;
using ReapDeep.Replay;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.Ingestion.Replay;

public static partial class ReplayEndpoint
{
    static readonly Regex IdPattern = IdRegex();

    public static void MapReplay(this IEndpointRouteBuilder app) => app.MapPost("/replay", Replay);

    static async Task<IResult> Replay(HttpContext ctx, ProjectCache projects, ReplayQuota quota, ReplayRepository repository,
        ReplayOptions options, IServiceProvider services, RegionOptions regions, ILoggerFactory loggers)
    {
        if (await ReadAsync(ctx) is not { } req) return Error(StatusCodes.Status400BadRequest, IngestionErrors.InvalidJson);
        if (string.IsNullOrEmpty(req.ApiKey)) return Error(StatusCodes.Status400BadRequest, ReplayErrors.ApiKeyRequired);
        if (!projects.IsLoaded) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (!projects.TryGetProject(req.ApiKey, out var project)) return Results.Unauthorized();
        if (ReapDeep.Analytics.RegionGuard.IsMisdirected(project.DataRegion, regions.Current))
            return RegionResponses.Misdirected(project.DataRegion, regions.Host(project.DataRegion));

        if (req.SessionId is not { Length: > 0 } sessionId || !IdPattern.IsMatch(sessionId) || Encoding.UTF8.GetByteCount(sessionId) > 200)
            return Error(StatusCodes.Status400BadRequest, ReplayErrors.InvalidSessionId);
        if (req.WindowId is not { Length: > 0 } windowId || !IdPattern.IsMatch(windowId) || Encoding.UTF8.GetByteCount(windowId) > 64)
            return Error(StatusCodes.Status400BadRequest, ReplayErrors.InvalidWindowId);
        if (string.IsNullOrWhiteSpace(req.DistinctId) || Encoding.UTF8.GetByteCount(req.DistinctId) > 200)
            return Error(StatusCodes.Status400BadRequest, ReplayErrors.InvalidDistinctId);
        if (req.Seq is not >= 0)
            return Error(StatusCodes.Status400BadRequest, ReplayErrors.InvalidSeq);
        if (req.Encoding is not ("gzip" or "none"))
            return Error(StatusCodes.Status400BadRequest, ReplayErrors.InvalidEncoding);
        if (ReplayPayload.Validate(req.Data, options.MaxDecodedBytes, out var data) is { } payloadError)
            return Error(payloadError == ReplayErrors.DataTooLarge ? StatusCodes.Status413PayloadTooLarge : StatusCodes.Status400BadRequest, payloadError);

        var now = DateTime.UtcNow;
        if (req.FirstTimestamp is not { } first || req.LastTimestamp is not { } last || first > last)
            return Error(StatusCodes.Status400BadRequest, ReplayErrors.InvalidTimestamps);
        DateTimeOffset firstOffset;
        DateTimeOffset lastOffset;
        try
        {
            firstOffset = DateTimeOffset.FromUnixTimeMilliseconds(first);
            lastOffset = DateTimeOffset.FromUnixTimeMilliseconds(last);
        }
        catch (ArgumentOutOfRangeException)
        {
            return Error(StatusCodes.Status400BadRequest, ReplayErrors.InvalidTimestamps);
        }
        if (firstOffset.UtcDateTime < now - EventTimestamps.MaxAge || lastOffset.UtcDateTime > now + EventTimestamps.MaxFuture)
            return Error(StatusCodes.Status400BadRequest, ReplayErrors.InvalidTimestamps);

        if (!project.ReplayEnabled || !ReapDeep.Analytics.ReplaySampling.IsSampled(sessionId, project.ReplaySampleRate)) return Results.NoContent();

        if (!await quota.TryReserveAsync(project.Id, 1))
        {
            ctx.Response.Headers.RetryAfter = "60";
            return Error(StatusCodes.Status429TooManyRequests, ReplayErrors.RateLimited);
        }

        if (services.GetService<IObjectStore>() is not { } store) return Error(StatusCodes.Status503ServiceUnavailable, ReplayErrors.StoreUnavailable);

        try
        {
            await store.PutAsync(ReplayObjectKey.Chunk(project.Id, sessionId, windowId, req.Seq.Value), data,
                req.Encoding == "gzip" ? "application/gzip" : "application/x-ndjson", ctx.RequestAborted);
            await repository.UpsertAsync(project.Id, sessionId, windowId, req.Seq.Value, req.DistinctId!, firstOffset.UtcDateTime,
                lastOffset.UtcDateTime, data.Length, first, last, req.Encoding, ctx.RequestAborted);
        }
        catch (Exception ex) when (!ctx.RequestAborted.IsCancellationRequested)
        {
            loggers.CreateLogger(typeof(ReplayEndpoint).FullName!).LogError(ex, "Replay chunk write failed");
            return Error(StatusCodes.Status503ServiceUnavailable, ReplayErrors.StoreFailed);
        }

        return Results.NoContent();
    }

    static IResult Error(int status, ReapDeep.Analytics.ApiError error) =>
        Results.Json(ErrorResponse.From(error), AppJsonContext.Default.ErrorResponse, statusCode: status);

    static async Task<ReplayRequest?> ReadAsync(HttpContext ctx)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync(ctx.Request.Body, AppJsonContext.Default.ReplayRequest, ctx.RequestAborted);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,200}$")]
    private static partial Regex IdRegex();
}
