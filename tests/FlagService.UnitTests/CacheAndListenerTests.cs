using FlagService.Api.Cache;
using FlagService.Api.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace FlagService.UnitTests;

public sealed class CacheAndListenerTests
{
    [Fact]
    public void ApiKeyCache_SupportsSetTryGetEvictAndClearAll()
    {
        var cache = new ApiKeyCache();
        var key1 = new CachedApiKey(Guid.NewGuid(), Guid.NewGuid(), "dev", "hash1");
        var key2 = new CachedApiKey(Guid.NewGuid(), Guid.NewGuid(), "prod", "hash2");

        cache.Set(key1);
        cache.Set(key2);
        Assert.Equal(2, cache.Count);
        Assert.True(cache.TryGet("hash1", out var hit));
        Assert.Equal(key1, hit);

        cache.Evict("hash1");
        Assert.False(cache.TryGet("hash1", out _));
        Assert.True(cache.TryGet("hash2", out _));

        cache.ClearAll();
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public async Task ApiKeyUsageFlusher_TouchDeduplicatesAndEmptyFlushReturnsZero()
    {
        using var sp = new ServiceCollection().BuildServiceProvider();
        using var flusher = new ApiKeyUsageFlusher(
            sp.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ApiKeyUsageFlusher>.Instance);

        Assert.Equal(0, await flusher.FlushAsync());

        var keyId = Guid.NewGuid();
        var t1 = new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddMinutes(2);

        flusher.Touch(keyId, t2);
        flusher.Touch(keyId, t1); // older touch must not overwrite newer
        Assert.Equal(1, flusher.PendingCount);
    }

    [Fact]
    public void Listener_BuildListenerConnectionString_EnforcesNonPooledKeepAlive()
    {
        var connStr = SnapshotInvalidationListener.BuildListenerConnectionString(
            "Host=localhost;Database=fickle;Username=fickle;Password=secret;Pooling=true");

        var parsed = new NpgsqlConnectionStringBuilder(connStr);
        Assert.False(parsed.Pooling);
        Assert.Equal(30, parsed.KeepAlive);
    }

    [Fact]
    public void Listener_ComputeBackoffDelay_GrowsExponentiallyWithJitterAndCapsAt5Seconds()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(250), SnapshotInvalidationListener.ComputeBackoffDelay(0, 0.0));
        Assert.Equal(TimeSpan.FromMilliseconds(250), SnapshotInvalidationListener.ComputeBackoffDelay(0, 0.5));
        Assert.Equal(TimeSpan.FromMilliseconds(300), SnapshotInvalidationListener.ComputeBackoffDelay(0, 1.0));
        Assert.Equal(TimeSpan.FromMilliseconds(500), SnapshotInvalidationListener.ComputeBackoffDelay(1, 0.5));
        Assert.Equal(TimeSpan.FromMilliseconds(5000), SnapshotInvalidationListener.ComputeBackoffDelay(10, 0.5));
        Assert.Equal(TimeSpan.FromMilliseconds(5000), SnapshotInvalidationListener.ComputeBackoffDelay(10, 1.0));
        Assert.Equal(TimeSpan.FromMilliseconds(4000), SnapshotInvalidationListener.ComputeBackoffDelay(10, 0.0));
    }

    [Fact]
    public async Task Listener_HandleNotification_RoutesEvictionsAndIgnoresInvalidPayloads()
    {
        var snapshotCache = new SnapshotCache();
        var apiKeyCache = new ApiKeyCache();
        var envId = Guid.NewGuid();

        await snapshotCache.GetOrLoadAsync(
            envId,
            _ => Task.FromResult<CachedSnapshot?>(SnapshotBuilder.Serialize(envId, "dev", 1, [])));
        apiKeyCache.Set(new CachedApiKey(Guid.NewGuid(), envId, "dev", "abc123hash"));

        var config = new ConfigurationBuilder().Build();
        using var listener = new SnapshotInvalidationListener(
            config,
            snapshotCache,
            apiKeyCache,
            NullLogger<SnapshotInvalidationListener>.Instance);

        Assert.False(listener.IsListening);

        // Invalid payloads do not throw or evict valid entries
        listener.HandleNotification(SnapshotInvalidationListener.EnvChangedChannel, "not-a-guid");
        listener.HandleNotification(SnapshotInvalidationListener.ApiKeyRevokedChannel, "   ");
        Assert.True(snapshotCache.TryGet(envId, out _));
        Assert.True(apiKeyCache.TryGet("abc123hash", out _));

        // Valid notifications evict targeted entries
        listener.HandleNotification(SnapshotInvalidationListener.EnvChangedChannel, envId.ToString());
        listener.HandleNotification(SnapshotInvalidationListener.ApiKeyRevokedChannel, "abc123hash");
        Assert.False(snapshotCache.TryGet(envId, out _));
        Assert.False(apiKeyCache.TryGet("abc123hash", out _));
    }
}
