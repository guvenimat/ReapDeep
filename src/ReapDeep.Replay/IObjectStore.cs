namespace ReapDeep.Replay;

public sealed record ObjectStoreObject(byte[] Data, string ContentType);

public interface IObjectStore
{
    Task EnsureBucketAsync(CancellationToken ct);
    Task PutAsync(string key, ReadOnlyMemory<byte> data, string contentType, CancellationToken ct);
    Task<ObjectStoreObject?> GetAsync(string key, CancellationToken ct);
    Task DeleteAsync(string key, CancellationToken ct);
    Task<IReadOnlyList<string>> ListKeysAsync(string prefix, CancellationToken ct);
    Task DeletePrefixAsync(string prefix, CancellationToken ct);
}
