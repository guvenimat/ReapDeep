namespace ReapDeep.Ingestion.Geo;

public sealed class GeoIpReloader(GeoLookup lookup, GeoIpOptions options) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.ReloadSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken)) lookup.ReloadIfChanged();
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
