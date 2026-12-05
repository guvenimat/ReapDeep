namespace ReapDeep.PersonWorker.Destinations;

public interface IDestinationRunner : IAsyncDisposable
{
    long DestinationId { get; }
    Task RunAsync(CancellationToken ct);
}

public interface IDestinationRunnerFactory
{
    IDestinationRunner Create(DestinationRepository.DestinationRecord destination, CancellationToken ct);
}
