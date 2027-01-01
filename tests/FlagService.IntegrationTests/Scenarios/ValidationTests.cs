using System.Net;
using System.Net.Http.Json;
using System.Text;
using FlagService.Api.Domain;
using FlagService.Api.Endpoints;
using FlagService.IntegrationTests.Fixtures;

namespace FlagService.IntegrationTests.Scenarios;

[Collection(PostgresIntegrationCollection.Name)]
public sealed class ValidationTests(PostgresContainerFixture fixture) : IAsyncLifetime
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

    [Theory]
    [InlineData("Boolean", "\"true\"")]
    [InlineData("Boolean", "1")]
    [InlineData("Number", "\"123\"")]
    [InlineData("Number", "true")]
    [InlineData("String", "123")]
    [InlineData("String", "true")]
    [InlineData("Json", "\"not-an-object\"")]
    [InlineData("Json", "42")]
    public async Task CreateEntry_WithMismatchedDefaultValueType_Returns400ProblemDetails(
        string valueTypeName,
        string invalidJsonLiteral)
    {
        using var editor = await _factory.CreateAuthenticatedClientAsync("Editor");
        var valueType = Enum.Parse<ConfigValueType>(valueTypeName);

        var request = new CreateEntryRequest(
            $"valid.key_{valueTypeName.ToLowerInvariant()}",
            ConfigKind.Config,
            valueType,
            IntegrationTestHelpers.RawJson(invalidJsonLiteral),
            "Type mismatch test",
            null);

        using var response = await editor.PostAsJsonAsync(
            "/api/admin/entries",
            request,
            IntegrationTestJson.Options);

        await response.AssertProblemDetailsAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SetOverride_StringifiedBooleanAndNumber_Returns400ProblemDetails()
    {
        using var editor = await _factory.CreateAuthenticatedClientAsync("Editor");
        await IntegrationTestHelpers.CreateEntryAsync(
            editor, "typed.bool_flag", ConfigKind.Flag, ConfigValueType.Boolean, "false");
        await IntegrationTestHelpers.CreateEntryAsync(
            editor, "typed.num_cfg", ConfigKind.Config, ConfigValueType.Number, "10");

        using var boolResponse = await editor.PutAsJsonAsync(
            "/api/admin/environments/dev/overrides/typed.bool_flag",
            new SetOverrideRequest(IntegrationTestHelpers.RawJson("\"true\""), ExpectedVersion: 0, Reason: null),
            IntegrationTestJson.Options);
        await boolResponse.AssertProblemDetailsAsync(HttpStatusCode.BadRequest);

        using var numberResponse = await editor.PutAsJsonAsync(
            "/api/admin/environments/dev/overrides/typed.num_cfg",
            new SetOverrideRequest(IntegrationTestHelpers.RawJson("\"123\""), ExpectedVersion: 0, Reason: null),
            IntegrationTestJson.Options);
        await numberResponse.AssertProblemDetailsAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task JsonEntryAndOverride_WithMalformedJsonPayload_Returns400ProblemDetails()
    {
        using var editor = await _factory.CreateAuthenticatedClientAsync("Editor");
        await IntegrationTestHelpers.CreateEntryAsync(
            editor, "typed.json_cfg", ConfigKind.Config, ConfigValueType.Json, "{\"a\":1}");

        using var malformedEntryContent = new StringContent(
            """{"key":"typed.bad_json","kind":"Config","valueType":"Json","defaultValue":{not-valid-json}}""",
            Encoding.UTF8,
            "application/json");
        using var entryResponse = await editor.PostAsync("/api/admin/entries", malformedEntryContent);
        await entryResponse.AssertProblemDetailsAsync(HttpStatusCode.BadRequest);

        using var malformedOverrideContent = new StringContent(
            """{"value":{"broken": [1, 2,},"expectedVersion":0}""",
            Encoding.UTF8,
            "application/json");
        using var overrideResponse = await editor.PutAsync(
            "/api/admin/environments/dev/overrides/typed.json_cfg",
            malformedOverrideContent);
        await overrideResponse.AssertProblemDetailsAsync(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("UPPERCASE")]
    [InlineData("has spaces")]
    [InlineData("ab")]
    [InlineData("-leading-dash")]
    [InlineData("bad/slash")]
    [InlineData("")]
    public async Task CreateEntry_WithInvalidKeyFormat_Returns400ProblemDetails(string invalidKey)
    {
        using var editor = await _factory.CreateAuthenticatedClientAsync("Editor");
        var request = new CreateEntryRequest(
            invalidKey,
            ConfigKind.Flag,
            ConfigValueType.Boolean,
            IntegrationTestHelpers.RawJson("true"),
            "Invalid key test",
            null);

        using var response = await editor.PostAsJsonAsync(
            "/api/admin/entries",
            request,
            IntegrationTestJson.Options);

        await response.AssertProblemDetailsAsync(HttpStatusCode.BadRequest);
    }
}
