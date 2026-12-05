using System.Text;
using System.Text.Json;
using ReapDeep.Destinations;

namespace ReapDeep.PersonWorker.Destinations;

public sealed class DestinationTestJob(
    DestinationRepository repository,
    DestinationSettingsReader reader,
    DestinationsOptions options,
    ILogger<DestinationTestJob> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        using var timer = new PeriodicTimer(options.ReconcileInterval);
        do
        {
            try
            {
                foreach (var id in await repository.ClaimTestsAsync(10, stoppingToken))
                    await RunAsync(id, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Destination test job failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    async Task RunAsync(long id, CancellationToken ct)
    {
        var destination = await repository.GetAsync(id, ct);
        if (destination is null || destination.Type != DestinationTypes.Kafka)
        {
            await repository.CompleteTestAsync(id, Result(false, "Destination is not an active Kafka destination"), DateTime.UtcNow, ct);
            return;
        }

        try
        {
            var config = DestinationConfigParser.ParseKafka(reader.Config(destination));
            var secrets = reader.ReadSecrets(destination);
            var unavailable = await DestinationKafkaGuard.CheckBootstrapAsync(config.BootstrapServers, options.AllowPrivateTargets, ct);
            if (unavailable is not null)
            {
                await repository.CompleteTestAsync(id, Result(false, unavailable), DateTime.UtcNow, ct);
                return;
            }
            var test = DestinationEvent.TryParse(DestinationTestEvent.Build(destination.ProjectId));
            if (test is null)
            {
                await repository.CompleteTestAsync(id, Result(false, "Test event could not be created"), DateTime.UtcNow, ct);
                return;
            }
            using var producer = new DestinationKafkaProducer(config, secrets);
            await producer.SendTestAsync(test, ct);
            await repository.CompleteTestAsync(id, Result(true, null), DateTime.UtcNow, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await repository.CompleteTestAsync(id, Result(false, ex.Message), DateTime.UtcNow, ct);
        }
    }

    static string Result(bool delivered, string? error)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("delivered", delivered);
            writer.WriteNull("response_status");
            if (error is null) writer.WriteNull("error");
            else writer.WriteString("error", error);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
