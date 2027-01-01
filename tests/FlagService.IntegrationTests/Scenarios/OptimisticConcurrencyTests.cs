using System.Net;
using System.Net.Http.Json;
using FlagService.Api.Domain;
using FlagService.Api.Endpoints;
using FlagService.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore;

namespace FlagService.IntegrationTests.Scenarios;

[Collection(PostgresIntegrationCollection.Name)]
public sealed class OptimisticConcurrencyTests(PostgresContainerFixture fixture) : IAsyncLifetime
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
    public async Task ConcurrentPut_SameKeyAndExpectedVersion_ReturnsOne200AndOne409WithCurrentState()
    {
        using var setupClient = await _factory.CreateAuthenticatedClientAsync("Editor", "setup@fickle.local");
        await IntegrationTestHelpers.CreateEntryAsync(
            setupClient, "concurrency.same_key", ConfigKind.Config, ConfigValueType.String, "\"default\"");
        await IntegrationTestHelpers.SetOverrideAsync(
            setupClient, "dev", "concurrency.same_key", "\"initial\"", expectedVersion: 0);

        using var clientA = await _factory.CreateAuthenticatedClientAsync("Editor", "alice@fickle.local");
        using var clientB = await _factory.CreateAuthenticatedClientAsync("Editor", "bob@fickle.local");

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var taskA = SendOverrideAsync(clientA, "dev", "concurrency.same_key", "\"alpha\"", expectedVersion: 1, gate.Task);
        var taskB = SendOverrideAsync(clientB, "dev", "concurrency.same_key", "\"beta\"", expectedVersion: 1, gate.Task);
        gate.SetResult();

        var responses = await Task.WhenAll(taskA, taskB);
        try
        {
            var okResponse = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
            var conflictResponse = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);

            var winner = await okResponse.Content.ReadFromJsonAsync<OverrideMutationResponseDto>(IntegrationTestJson.Options);
            Assert.NotNull(winner);
            Assert.NotNull(winner.Override);
            Assert.Equal(2, winner.Override.Version);

            var problem = await conflictResponse.AssertProblemDetailsAsync(HttpStatusCode.Conflict);
            Assert.Equal(2, problem.GetProperty("currentVersion").GetInt32());
            Assert.Equal(winner.Override.Value.GetString(), problem.GetProperty("currentValue").GetString());
        }
        finally
        {
            foreach (var r in responses)
            {
                r.Dispose();
            }
        }
    }

    [Fact]
    public async Task ConcurrentPut_DifferentKeysInSameEnvironment_BothSucceedAndIncrementRevisionByTwo()
    {
        using var setupClient = await _factory.CreateAuthenticatedClientAsync("Editor", "setup@fickle.local");
        await IntegrationTestHelpers.CreateEntryAsync(
            setupClient, "concurrency.key_a", ConfigKind.Config, ConfigValueType.Number, "0");
        await IntegrationTestHelpers.CreateEntryAsync(
            setupClient, "concurrency.key_b", ConfigKind.Config, ConfigValueType.Number, "0");

        var envBefore = await IntegrationTestHelpers.GetEnvironmentAsync(setupClient, "dev");

        using var clientA = await _factory.CreateAuthenticatedClientAsync("Editor", "alice@fickle.local");
        using var clientB = await _factory.CreateAuthenticatedClientAsync("Editor", "bob@fickle.local");

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var taskA = SendOverrideAsync(clientA, "dev", "concurrency.key_a", "10", expectedVersion: 0, gate.Task);
        var taskB = SendOverrideAsync(clientB, "dev", "concurrency.key_b", "20", expectedVersion: 0, gate.Task);
        gate.SetResult();

        var responses = await Task.WhenAll(taskA, taskB);
        try
        {
            Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        }
        finally
        {
            foreach (var r in responses)
            {
                r.Dispose();
            }
        }

        await using var verifyDb = fixture.CreateDbContext();
        var envAfter = await verifyDb.Environments.AsNoTracking().SingleAsync(e => e.Slug == "dev");
        Assert.Equal(envBefore.Revision + 2, envAfter.Revision);
    }

    private static async Task<HttpResponseMessage> SendOverrideAsync(
        HttpClient client,
        string envSlug,
        string key,
        string valueJson,
        int expectedVersion,
        Task waitForGate)
    {
        await waitForGate;
        return await client.PutAsJsonAsync(
            $"/api/admin/environments/{envSlug}/overrides/{key}",
            new SetOverrideRequest(IntegrationTestHelpers.RawJson(valueJson), expectedVersion, Reason: null),
            IntegrationTestJson.Options);
    }
}
