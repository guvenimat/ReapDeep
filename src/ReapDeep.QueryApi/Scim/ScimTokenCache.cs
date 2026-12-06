using System.Collections.Concurrent;

namespace ReapDeep.QueryApi.Scim;

public sealed class ScimTokenCache(ScimOptions options)
{
    readonly ConcurrentDictionary<string, (ScimRepository.ScimTokenRecord? Token, DateTime ExpiresAtUtc)> _entries = new();

    public bool TryGet(string hash, out ScimRepository.ScimTokenRecord? token)
    {
        token = null;
        if (!_entries.TryGetValue(hash, out var entry)) return false;
        if (entry.ExpiresAtUtc <= DateTime.UtcNow)
        {
            _entries.TryRemove(hash, out _);
            return false;
        }
        token = entry.Token;
        return true;
    }

    public void Set(string hash, ScimRepository.ScimTokenRecord? token) =>
        _entries[hash] = (token, DateTime.UtcNow.AddSeconds(options.TokenCacheSeconds));

    public void RemoveToken(long tokenId)
    {
        foreach (var pair in _entries)
            if (pair.Value.Token?.Id == tokenId) _entries.TryRemove(pair.Key, out _);
    }
}
