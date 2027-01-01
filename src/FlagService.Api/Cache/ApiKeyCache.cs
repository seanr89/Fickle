using System.Collections.Concurrent;

namespace FlagService.Api.Cache;

public sealed record CachedApiKey(
    Guid ApiKeyId,
    Guid EnvironmentId,
    string EnvironmentSlug,
    string KeyHash);

public sealed class ApiKeyCache
{
    private readonly ConcurrentDictionary<string, CachedApiKey> _cache = new(StringComparer.Ordinal);

    public int Count => _cache.Count;

    public bool TryGet(string keyHash, out CachedApiKey? apiKey) =>
        _cache.TryGetValue(keyHash, out apiKey);

    public void Set(CachedApiKey apiKey) =>
        _cache[apiKey.KeyHash] = apiKey;

    public void Evict(string keyHash) =>
        _cache.TryRemove(keyHash, out _);

    public void ClearAll() =>
        _cache.Clear();
}
