using System.Net;
using System.Text.Json;
using FlagService.Api.Domain;
using FlagService.IntegrationTests.Fixtures;

namespace FlagService.IntegrationTests.Scenarios;

[Collection(PostgresIntegrationCollection.Name)]
public sealed class MultiReplicaInvalidationTests(PostgresContainerFixture fixture) : IAsyncLifetime
{
    private FlagServiceAppFactory _replicaA = null!;
    private FlagServiceAppFactory _replicaB = null!;

    public async Task InitializeAsync()
    {
        await fixture.ResetAndSeedAsync();

        _replicaA = new FlagServiceAppFactory(fixture.ConnectionString, listenerEnabled: true);
        _replicaB = new FlagServiceAppFactory(fixture.ConnectionString, listenerEnabled: true);

        // Wait until both replicas report /health/ready = 200 (PostgreSQL LISTEN sockets live).
        await Task.WhenAll(
            _replicaA.WaitForReadyAsync(),
            _replicaB.WaitForReadyAsync());
    }

    public async Task DisposeAsync()
    {
        await _replicaA.DisposeAsync();
        await _replicaB.DisposeAsync();
    }

    [Fact]
    public async Task OverrideMutationAndApiKeyRevocation_OnReplicaA_InvalidateReplicaBViaListenNotify()
    {
        using var adminA = await _replicaA.CreateAuthenticatedClientAsync("Admin", "admin@fickle.local");
        using var sdkB = _replicaB.CreateAnonymousClient();

        await IntegrationTestHelpers.CreateEntryAsync(
            adminA, "replica.sync_flag", ConfigKind.Flag, ConfigValueType.Boolean, "false");
        var apiKey = await IntegrationTestHelpers.CreateApiKeyAsync(adminA, "dev", "replica-b-poller");

        // Warm SnapshotCache and ApiKeyCache on Replica B.
        long initialRevision;
        string initialETag;
        using (var warmResponse = await IntegrationTestHelpers.GetSnapshotAsync(sdkB, apiKey.RawKey))
        {
            Assert.Equal(HttpStatusCode.OK, warmResponse.StatusCode);
            initialETag = warmResponse.Headers.ETag!.Tag;
            var payload = await warmResponse.ReadJsonElementAsync();
            initialRevision = payload.GetProperty("revision").GetInt64();
            Assert.False(payload.GetProperty("values").GetProperty("replica.sync_flag").GetBoolean());
        }

        // Confirm Replica B returns 304 from warm cache with 0 DB calls.
        _replicaB.SqlInterceptor.ResetCount();
        using (var cachedResponse = await IntegrationTestHelpers.GetSnapshotAsync(sdkB, apiKey.RawKey, initialETag))
        {
            Assert.Equal(HttpStatusCode.NotModified, cachedResponse.StatusCode);
            Assert.Equal(0, _replicaB.SqlInterceptor.CommandCount);
        }

        // Mutate override on Replica A -> LISTEN/NOTIFY invalidates Replica B SnapshotCache.
        var mutation = await IntegrationTestHelpers.SetOverrideAsync(
            adminA, "dev", "replica.sync_flag", "true", expectedVersion: 0);
        Assert.True(mutation.Revision > initialRevision);

        var updatedPayload = await PollUntilAsync(
            async () =>
            {
                using var response = await IntegrationTestHelpers.GetSnapshotAsync(sdkB, apiKey.RawKey);
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    return (false, default(JsonElement));
                }

                var json = await response.ReadJsonElementAsync();
                var rev = json.GetProperty("revision").GetInt64();
                var val = json.GetProperty("values").GetProperty("replica.sync_flag").GetBoolean();
                return (rev == mutation.Revision && val, json);
            },
            TimeSpan.FromSeconds(5),
            "Timed out waiting for Replica B to serve invalidated snapshot after mutation on Replica A.");

        Assert.Equal(mutation.Revision, updatedPayload.GetProperty("revision").GetInt64());
        Assert.True(updatedPayload.GetProperty("values").GetProperty("replica.sync_flag").GetBoolean());

        // Revoke API key on Replica A -> LISTEN/NOTIFY evicts Replica B ApiKeyCache.
        using (var revokeResponse = await adminA.DeleteAsync($"/api/admin/api-keys/{apiKey.Id}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, revokeResponse.StatusCode);
        }

        await PollUntilAsync(
            async () =>
            {
                using var response = await IntegrationTestHelpers.GetSnapshotAsync(sdkB, apiKey.RawKey);
                return (response.StatusCode == HttpStatusCode.Unauthorized, true);
            },
            TimeSpan.FromSeconds(5),
            "Timed out waiting for Replica B to reject revoked API key with 401 Unauthorized.");
    }

    private static async Task<T> PollUntilAsync<T>(
        Func<Task<(bool Matched, T Value)>> probe,
        TimeSpan timeout,
        string timeoutMessage)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var (matched, value) = await probe();
            if (matched)
            {
                return value;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException(timeoutMessage);
    }
}
