using System.Collections.Concurrent;
using FlagService.Api.Domain;

namespace FlagService.Api.Cache;

public sealed class SnapshotCache
{
    private readonly ConcurrentDictionary<Guid, CachedSnapshot> _cache = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _locks = new();
    private readonly ConcurrentDictionary<Guid, long> _envGenerations = new();
    private long _globalGeneration;

    public int Count => _cache.Count;

    public bool TryGet(Guid environmentId, out CachedSnapshot? snapshot) =>
        _cache.TryGetValue(environmentId, out snapshot);

    public async Task<CachedSnapshot?> GetOrLoadAsync(
        Guid environmentId,
        Func<CancellationToken, Task<CachedSnapshot?>> loader,
        CancellationToken cancellationToken = default)
    {
        if (_cache.TryGetValue(environmentId, out var cached))
        {
            return cached;
        }

        var gate = _locks.GetOrAdd(environmentId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(environmentId, out cached))
            {
                return cached;
            }

            var capturedGlobalGen = Volatile.Read(ref _globalGeneration);
            var capturedEnvGen = GetEnvGeneration(environmentId);

            var loaded = await loader(cancellationToken).ConfigureAwait(false);
            if (loaded is null)
            {
                return null;
            }

            // Avoid repopulating the cache with stale data if an eviction or ClearAll ran mid-load.
            if (Volatile.Read(ref _globalGeneration) == capturedGlobalGen &&
                GetEnvGeneration(environmentId) == capturedEnvGen)
            {
                _cache[environmentId] = loaded;
            }

            return loaded;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Evict(Guid environmentId)
    {
        _envGenerations.AddOrUpdate(environmentId, 1, static (_, current) => current + 1);
        _cache.TryRemove(environmentId, out _);
    }

    public void ClearAll()
    {
        Interlocked.Increment(ref _globalGeneration);
        _cache.Clear();
    }

    private long GetEnvGeneration(Guid environmentId) =>
        _envGenerations.TryGetValue(environmentId, out var gen) ? gen : 0;
}
