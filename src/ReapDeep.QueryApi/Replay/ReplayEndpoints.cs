using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Replay;

public static partial class ReplayEndpoints
{
    static readonly Regex SessionPattern = SessionRegex();
    static readonly Regex WindowPattern = WindowRegex();

    public static void MapReplay(this RouteGroupBuilder api)
    {
        api.MapGet("/recordings", List);
        api.MapGet("/recordings/{sessionId}", Get);
        api.MapGet("/recordings/{sessionId}/chunks/{seq:int}", Chunk);
        api.MapGet("/recordings/{sessionId}/chunks", Batch);
        api.MapGet("/recordings/{sessionId}/events", Events);
        api.MapDelete("/recordings/{sessionId}", Delete).RequireManager();
    }

    static async Task<IResult> List(ProjectContext project, ReplayService replay,
        [FromQuery(Name = "from")] string? from, [FromQuery(Name = "to")] string? to,
        [FromQuery(Name = "distinct_id")] string? distinctId, [FromQuery(Name = "person_id")] string? personId,
        [FromQuery(Name = "cursor")] string? cursor, CancellationToken ct)
    {
        Guid? person = null;
        if (personId is not null)
        {
            Ensure.That(Guid.TryParse(personId, out var parsed), ReplayErrors.InvalidPersonId);
            person = parsed;
        }
        return ApiResults.Ok(await replay.ListAsync(project, from, to, distinctId, person, cursor, ct), AppJsonContext.Default.ReplaySessionsResponse);
    }

    static async Task<IResult> Get(string sessionId, ProjectContext project, ReplayService replay, CancellationToken ct)
    {
        Ensure.That(SessionPattern.IsMatch(sessionId), ReplayErrors.InvalidSessionId);
        var detail = await replay.GetAsync(project, sessionId, ct);
        return detail is null ? ApiResults.NotFound(ReplayErrors.RecordingNotFound) : ApiResults.Ok(detail, AppJsonContext.Default.ReplaySessionDetail);
    }

    static async Task<IResult> Chunk(string sessionId, int seq, ProjectContext project, ReplayService replay,
        [FromQuery(Name = "window_id")] string? windowId, CancellationToken ct)
    {
        Ensure.That(SessionPattern.IsMatch(sessionId), ReplayErrors.InvalidSessionId);
        Ensure.That(windowId is not null && WindowPattern.IsMatch(windowId), ReplayErrors.InvalidWindowId);
        Ensure.That(seq >= 0, ReplayErrors.InvalidMaxBytes);
        var chunk = await replay.ChunkAsync(project, sessionId, windowId!, seq, ct);
        return chunk is null ? ApiResults.NotFound(ReplayErrors.ChunkNotFound) : Results.Bytes(chunk.Data, chunk.ContentType);
    }

    static async Task<IResult> Batch(string sessionId, ProjectContext project, ReplayService replay,
        [FromQuery(Name = "window_id")] string? windowId, [FromQuery(Name = "from_seq")] int? fromSeq,
        [FromQuery(Name = "max_bytes")] int? maxBytes, CancellationToken ct)
    {
        Ensure.That(SessionPattern.IsMatch(sessionId), ReplayErrors.InvalidSessionId);
        Ensure.That(windowId is not null && WindowPattern.IsMatch(windowId), ReplayErrors.InvalidWindowId);
        Ensure.That(fromSeq is null or >= 0, ReplayErrors.InvalidMaxBytes);
        Ensure.That(maxBytes is null or > 0, ReplayErrors.InvalidMaxBytes);
        var response = await replay.BatchAsync(project, sessionId, windowId!, fromSeq ?? 0, maxBytes, ct);
        return response is null ? ApiResults.NotFound(ReplayErrors.ChunkNotFound) : ApiResults.Ok(response, AppJsonContext.Default.ReplayChunksResponse);
    }

    static async Task<IResult> Events(string sessionId, ProjectContext project, ReplayService replay, CancellationToken ct)
    {
        Ensure.That(SessionPattern.IsMatch(sessionId), ReplayErrors.InvalidSessionId);
        var response = await replay.EventsAsync(project, sessionId, ct);
        return response is null ? ApiResults.NotFound(ReplayErrors.RecordingNotFound) : ApiResults.Ok(response, AppJsonContext.Default.EventsResponse);
    }

    static async Task<IResult> Delete(string sessionId, ProjectContext project, ReplayService replay, CancellationToken ct)
    {
        Ensure.That(SessionPattern.IsMatch(sessionId), ReplayErrors.InvalidSessionId);
        return await replay.DeleteAsync(project, sessionId, ct) ? Results.NoContent() : ApiResults.NotFound(ReplayErrors.RecordingNotFound);
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,200}$")]
    private static partial Regex SessionRegex();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex WindowRegex();
}
