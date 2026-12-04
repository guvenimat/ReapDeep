using System.Text;
using System.Text.Json.Nodes;
using Dapper;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Alerts;
using ReapDeep.QueryApi.Analytics;
using ReapDeep.QueryApi.Auth;
using ReapDeep.QueryApi.Catalog;
using ReapDeep.QueryApi.Experiments;
using ReapDeep.QueryApi.Infrastructure;
using ReapDeep.QueryApi.Metadata;

namespace ReapDeep.QueryApi.Ai;

public sealed class DigestJob(DigestRepository schedules, DigestService digests, ReapDeep.QueryApi.Notifications.NotificationRepository notifications,
    AiOptions options, ILogger<DigestJob> log) : BackgroundService
{
    static readonly TimeSpan Lease = TimeSpan.FromMinutes(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var poll = options.DigestPollInterval;
        using var timer = new PeriodicTimer(poll);
        do
        {
            try
            {
                foreach (var schedule in await schedules.ClaimDueAsync(3, DateTime.UtcNow + Lease, stoppingToken))
                    await RunAsync(schedule, stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError(e, "Digest job failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    async Task RunAsync(DigestRepository.ScheduleRecord s, CancellationToken ct)
    {
        var project = ProjectContext.Create(s.ProjectId, s.Timezone, null, null, log);
        var runDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, project.TimeZone));
        var period = DigestRules.PeriodFor(s.Frequency, runDay);
        string? error;
        var transient = false;
        try
        {
            var (answer, noteId) = await digests.WriteAsync(project, period, "schedule", ct);
            error = await digests.EmailAsync(s.ProjectName, period, answer, [.. DigestRepository.Split(s.EmailTo)], noteId, ct);
            await notifications.AddAsync(s.ProjectId, ReapDeep.QueryApi.Notifications.NotificationKinds.Note,
                $"Strategy note for {period.FromText} to {period.ToText ?? "today"}", answer.Summary, "#/ai", ct);
            log.LogInformation("Project {Project}: scheduled strategy note written for {From} to {To}", s.ProjectId, period.FromText, period.ToText);
        }
        catch (Exception e) when (e is AiDisabledException or AiUnavailableException or AiQuotaException or ValidationException)
        {
            error = e.Message;
            transient = e is AiUnavailableException;
            log.LogWarning("Project {Project}: scheduled strategy note failed: {Error}", s.ProjectId, e.Message);
        }
        var (next, failed, gaveUp) = DigestRules.AfterRun(s.Frequency, s.Weekday, s.MonthDay, s.Hour, project.TimeZone, DateTime.UtcNow, transient, s.FailedAttempts);
        if (gaveUp)
            await notifications.AddAsync(s.ProjectId, ReapDeep.QueryApi.Notifications.NotificationKinds.Note,
                $"Strategy note for {period.FromText} to {period.ToText ?? "today"} could not be written", error ?? "", "#/ai", ct);
        await schedules.FinishRunAsync(s.ProjectId, next, error, failed, ct);
    }
}
