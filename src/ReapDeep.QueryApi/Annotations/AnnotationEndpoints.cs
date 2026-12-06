using System.Globalization;
using Dapper;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Infrastructure;

namespace ReapDeep.QueryApi.Annotations;

public sealed record AnnotationBody(string? Day, string? Content);
public sealed record AnnotationRow(long Id, string Day, string Content, string? CreatedBy, DateTime CreatedAt);
public sealed record AnnotationsResponse(List<AnnotationRow> Annotations);

public static class AnnotationEndpoints
{
    public const int MaxContentLength = 300;
    public const int MaxRangeDays = 800;
    const int DefaultRangeDays = 365;

    public static void MapAnnotations(this RouteGroupBuilder api)
    {
        api.MapGet("/annotations", List);
        api.MapPost("/annotations", Create).RequireEditor();
        api.MapDelete("/annotations/{id:long}", Delete).RequireEditor();
    }

    static async Task<IResult> List(ProjectContext project, AnnotationRepository annotations, string? from, string? to, CancellationToken ct)
    {
        var end = to is null ? DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1) : Day(to, "to");
        var start = from is null ? end.AddDays(-DefaultRangeDays) : Day(from, "from");
        Ensure.That(start <= end, AnnotationErrors.FromAfterTo);
        Ensure.That(end.DayNumber - start.DayNumber <= MaxRangeDays, AnnotationErrors.RangeTooLong(MaxRangeDays));
        return ApiResults.Ok(new AnnotationsResponse(await annotations.ListAsync(project.ProjectId, Text(start), Text(end), ct)),
            AppJsonContext.Default.AnnotationsResponse);
    }

    static async Task<IResult> Create(AnnotationBody req, ProjectContext project, AnnotationRepository annotations, CancellationToken ct)
    {
        var day = Day(req.Day, "day");
        var content = Ensure.NotBlank(req.Content, "content", MaxContentLength);
        var row = await annotations.CreateAsync(project.ProjectId, Text(day), content, project.UserId!.Value, ct);
        return ApiResults.Created(row, AppJsonContext.Default.AnnotationRow);
    }

    static async Task<IResult> Delete(long id, ProjectContext project, AnnotationRepository annotations, CancellationToken ct) =>
        await annotations.DeleteAsync(project.ProjectId, id, ct) ? Results.NoContent() : ApiResults.NotFound(AnnotationErrors.AnnotationNotFound);

    public static DateOnly Day(string? value, string name)
    {
        Ensure.That(DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day),
            AnnotationErrors.MustDateYyyyMmDd(name));
        Ensure.That(day.Year is >= 2000 and <= 2100, AnnotationErrors.YearOutOfRange(name));
        return day;
    }

    static string Text(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
