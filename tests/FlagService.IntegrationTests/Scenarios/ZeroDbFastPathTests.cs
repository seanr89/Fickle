using System.Net;
using FlagService.Api.Domain;
using FlagService.IntegrationTests.Fixtures;

namespace FlagService.IntegrationTests.Scenarios;

[Collection(PostgresIntegrationCollection.Name)]
public sealed class ZeroDbFastPathTests(PostgresContainerFixture fixture) : IAsyncLifetime
{
    private FlagServiceAppFactory _factory = null!;

    public async Task InitializeAsync()
    {
        await fixture.ResetAndSeedAsync();
        _factory = new FlagServiceAppFactory(fixture.ConnectionString, listenerEnabled: true);
        await _factory.WaitForReadyAsync();
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task SnapshotPoll_WithMatchingETag_Returns304WithZeroSqlCommands()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync("Admin");
        await IntegrationTestHelpers.CreateEntryAsync(
            admin, "fastpath.enabled", ConfigKind.Flag, ConfigValueType.Boolean, "true");
        var apiKey = await IntegrationTestHelpers.CreateApiKeyAsync(admin, "dev", "fastpath-client");

        using var sdkClient = _factory.CreateAnonymousClient();

        // First poll warms both ApiKeyCache and SnapshotCache.
        using var firstResponse = await IntegrationTestHelpers.GetSnapshotAsync(sdkClient, apiKey.RawKey);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

        var etag = firstResponse.Headers.ETag?.Tag;
        Assert.False(string.IsNullOrWhiteSpace(etag));

        var payload = await firstResponse.ReadJsonElementAsync();
        Assert.Equal("dev", payload.GetProperty("environment").GetString());
        Assert.True(payload.GetProperty("values").GetProperty("fastpath.enabled").GetBoolean());

        // Reset SQL counter and verify conditional GET hits zero database commands.
        _factory.SqlInterceptor.ResetCount();

        using var secondResponse = await IntegrationTestHelpers.GetSnapshotAsync(sdkClient, apiKey.RawKey, etag);
        Assert.Equal(HttpStatusCode.NotModified, secondResponse.StatusCode);
        Assert.Equal(etag, secondResponse.Headers.ETag?.Tag);
        var body = await secondResponse.Content.ReadAsByteArrayAsync();
        Assert.Empty(body);
        Assert.Equal(0, _factory.SqlInterceptor.CommandCount);
    }

    [Fact]
    public async Task SnapshotPoll_WithWeakOrListETag_Returns304WithZeroSqlCommands()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync("Admin");
        var apiKey = await IntegrationTestHelpers.CreateApiKeyAsync(admin, "dev", "etag-variants-client");

        using var sdkClient = _factory.CreateAnonymousClient();
        using var firstResponse = await IntegrationTestHelpers.GetSnapshotAsync(sdkClient, apiKey.RawKey);
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);

        var etag = firstResponse.Headers.ETag!.Tag;

        _factory.SqlInterceptor.ResetCount();
        using var weakResponse = await IntegrationTestHelpers.GetSnapshotAsync(sdkClient, apiKey.RawKey, $"W/{etag}");
        Assert.Equal(HttpStatusCode.NotModified, weakResponse.StatusCode);

        using var listResponse = await IntegrationTestHelpers.GetSnapshotAsync(sdkClient, apiKey.RawKey, $"\"999\", {etag}");
        Assert.Equal(HttpStatusCode.NotModified, listResponse.StatusCode);

        Assert.Equal(0, _factory.SqlInterceptor.CommandCount);
    }
}
