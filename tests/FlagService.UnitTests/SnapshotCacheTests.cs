using FlagService.Api.Cache;
using FlagService.Api.Domain;

namespace FlagService.UnitTests;

public sealed class SnapshotCacheTests
{
    [Fact]
    public async Task GetOrLoadAsync_SingleFlight_LoadsOnlyOnceForConcurrentCallers()
    {
        var cache = new SnapshotCache();
        var envId = Guid.NewGuid();
        var loadCount = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, 16)
            .Select(_ => cache.GetOrLoadAsync(envId, async ct =>
            {
                Interlocked.Increment(ref loadCount);
                await gate.Task.WaitAsync(ct);
                return SnapshotBuilder.Serialize(envId, "dev", 10, [new SnapshotEntry("a.flag", "true")]);
            }))
            .ToArray();

        await Task.Delay(30);
        gate.SetResult();

        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, loadCount);
        Assert.All(results, r =>
        {
            Assert.NotNull(r);
            Assert.Equal("\"10\"", r.ETag);
        });
        Assert.True(cache.TryGet(envId, out var cached));
        Assert.Equal("\"10\"", cached!.ETag);
    }

    [Fact]
    public async Task GetOrLoadAsync_DifferentEnvironments_LoadConcurrently()
    {
        var cache = new SnapshotCache();
        var env1 = Guid.NewGuid();
        var env2 = Guid.NewGuid();
        var bothEntered = new CountdownEvent(2);

        var t1 = Task.Run(() => cache.GetOrLoadAsync(env1, ct =>
        {
            bothEntered.Signal();
            Assert.True(bothEntered.Wait(TimeSpan.FromSeconds(5), ct));
            return Task.FromResult<CachedSnapshot?>(SnapshotBuilder.Serialize(env1, "dev", 1, []));
        }));

        var t2 = Task.Run(() => cache.GetOrLoadAsync(env2, ct =>
        {
            bothEntered.Signal();
            Assert.True(bothEntered.Wait(TimeSpan.FromSeconds(5), ct));
            return Task.FromResult<CachedSnapshot?>(SnapshotBuilder.Serialize(env2, "prod", 2, []));
        }));

        var results = await Task.WhenAll(t1, t2);
        Assert.Equal("dev", results[0]!.EnvironmentSlug);
        Assert.Equal("prod", results[1]!.EnvironmentSlug);
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public async Task Evict_WhileLoading_PreventsStaleCachePopulation()
    {
        var cache = new SnapshotCache();
        var envId = Guid.NewGuid();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var loadTask = cache.GetOrLoadAsync(envId, async ct =>
        {
            started.SetResult();
            await release.Task.WaitAsync(ct);
            return SnapshotBuilder.Serialize(envId, "prod", 1, []);
        });

        await started.Task;
        cache.Evict(envId);
        release.SetResult();

        var returned = await loadTask;
        Assert.NotNull(returned);
        // Must NOT have stored the stale snapshot fetched before Evict.
        Assert.False(cache.TryGet(envId, out _));
    }

    [Fact]
    public async Task ClearAll_WhileLoading_PreventsStaleCachePopulation()
    {
        var cache = new SnapshotCache();
        var envId = Guid.NewGuid();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var loadTask = cache.GetOrLoadAsync(envId, async ct =>
        {
            started.SetResult();
            await release.Task.WaitAsync(ct);
            return SnapshotBuilder.Serialize(envId, "prod", 1, []);
        });

        await started.Task;
        cache.ClearAll();
        release.SetResult();

        _ = await loadTask;
        Assert.False(cache.TryGet(envId, out _));
    }

    [Fact]
    public async Task GetOrLoadAsync_NullResult_IsNotCached()
    {
        var cache = new SnapshotCache();
        var envId = Guid.NewGuid();

        var result = await cache.GetOrLoadAsync(envId, _ => Task.FromResult<CachedSnapshot?>(null));
        Assert.Null(result);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public async Task Evict_And_ClearAll_RemoveCachedEntries()
    {
        var cache = new SnapshotCache();
        var env1 = Guid.NewGuid();
        var env2 = Guid.NewGuid();

        await cache.GetOrLoadAsync(env1, _ => Task.FromResult<CachedSnapshot?>(SnapshotBuilder.Serialize(env1, "dev", 1, [])));
        await cache.GetOrLoadAsync(env2, _ => Task.FromResult<CachedSnapshot?>(SnapshotBuilder.Serialize(env2, "prod", 2, [])));
        Assert.Equal(2, cache.Count);

        cache.Evict(env1);
        Assert.False(cache.TryGet(env1, out _));
        Assert.True(cache.TryGet(env2, out _));

        cache.ClearAll();
        Assert.Equal(0, cache.Count);
    }
}
