using Microsoft.AspNetCore.Diagnostics;
using MySqlConnector;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Ai;
using ReapDeep.QueryApi.Cohorts;

namespace ReapDeep.QueryApi.Infrastructure;

public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> log) : IExceptionHandler
{
    const string BusyRetryAfterSeconds = "5";

    public async ValueTask<bool> TryHandleAsync(HttpContext ctx, Exception exception, CancellationToken ct)
    {
        var failure = exception is MySqlException db ? StarRocksErrors.Classify(db) : (StarRocksFailure?)null;
        var (status, error) = exception switch
        {
            ValidationException e => (StatusCodes.Status400BadRequest, e.Error),
            ReapDeep.QueryApi.Sso.SsoConflictException e => (StatusCodes.Status409Conflict, e.Error),
            CohortNotFoundException e => (StatusCodes.Status404NotFound, e.Error),
            CohortNotReadyException e => (StatusCodes.Status409Conflict, e.Error),
            AiDisabledException e => (StatusCodes.Status403Forbidden, e.Error),
            AiQuotaException e => (StatusCodes.Status429TooManyRequests, e.Error),
            AiUnavailableException e => (StatusCodes.Status503ServiceUnavailable, e.Error),
            MySqlException => failure switch
            {
                StarRocksFailure.ResourceLimit => (StatusCodes.Status503ServiceUnavailable, ApiErrors.ResourceLimit),
                StarRocksFailure.Busy => (StatusCodes.Status503ServiceUnavailable, ApiErrors.DatabaseBusy),
                StarRocksFailure.Unavailable => (StatusCodes.Status503ServiceUnavailable, ApiErrors.DatabaseUnavailable),
                _ => (StatusCodes.Status502BadGateway, ApiErrors.QueryFailed),
            },
            _ => (0, (ApiError?)null),
        };
        if (status == 0 || error is null) return false;

        if (failure is not null) log.LogError(exception, "StarRocks query failed");
        ctx.Response.StatusCode = status;
        if (failure == StarRocksFailure.Busy) ctx.Response.Headers.RetryAfter = BusyRetryAfterSeconds;
        await ctx.Response.WriteAsJsonAsync(ErrorResponse.From(error), AppJsonContext.Default.ErrorResponse, cancellationToken: ct);
        return true;
    }
}
