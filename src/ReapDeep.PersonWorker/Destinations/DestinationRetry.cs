namespace ReapDeep.PersonWorker.Destinations;

public static class DestinationRetry
{
    public static TimeSpan Delay(int attempt, TimeSpan? retryAfter, int retryMaxSeconds)
    {
        var backoff = TimeSpan.FromSeconds(Math.Pow(2, Math.Max(0, attempt - 1)));
        var delay = retryAfter is { } requested && requested > backoff ? requested : backoff;
        var max = TimeSpan.FromSeconds(retryMaxSeconds);
        return delay > max ? max : delay;
    }
}
