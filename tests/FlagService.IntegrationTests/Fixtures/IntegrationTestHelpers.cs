using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FlagService.Api.Domain;
using FlagService.Api.Endpoints;

namespace FlagService.IntegrationTests.Fixtures;

public static class IntegrationTestHelpers
{
    public static JsonElement RawJson(string json) => JsonElementHelper.ParseRaw(json);

    public static async Task<MatrixEntryDto> CreateEntryAsync(
        HttpClient client,
        string key,
        ConfigKind kind,
        ConfigValueType valueType,
        string defaultValueJson,
        string description = "Integration test entry",
        string? reason = null)
    {
        var request = new CreateEntryRequest(
            key,
            kind,
            valueType,
            RawJson(defaultValueJson),
            description,
            reason);

        using var response = await client.PostAsJsonAsync(
            "/api/admin/entries",
            request,
            IntegrationTestJson.Options);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<MatrixEntryDto>(IntegrationTestJson.Options);
        Assert.NotNull(dto);
        return dto;
    }

    public static async Task<OverrideMutationResponseDto> SetOverrideAsync(
        HttpClient client,
        string envSlug,
        string key,
        string valueJson,
        int expectedVersion,
        string? reason = null)
    {
        var request = new SetOverrideRequest(RawJson(valueJson), expectedVersion, reason);
        using var response = await client.PutAsJsonAsync(
            $"/api/admin/environments/{envSlug}/overrides/{key}",
            request,
            IntegrationTestJson.Options);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<OverrideMutationResponseDto>(IntegrationTestJson.Options);
        Assert.NotNull(dto);
        return dto;
    }

    public static async Task<CreateApiKeyResponseDto> CreateApiKeyAsync(
        HttpClient adminClient,
        string envSlug,
        string label)
    {
        var request = new CreateApiKeyRequest(envSlug, label);
        using var response = await adminClient.PostAsJsonAsync(
            "/api/admin/api-keys",
            request,
            IntegrationTestJson.Options);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<CreateApiKeyResponseDto>(IntegrationTestJson.Options);
        Assert.NotNull(dto);
        return dto;
    }

    public static async Task<HttpResponseMessage> GetSnapshotAsync(
        HttpClient client,
        string apiKey,
        string? ifNoneMatch = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/sdk/snapshot");
        request.Headers.Add("X-Api-Key", apiKey);
        if (ifNoneMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        }

        return await client.SendAsync(request);
    }

    public static async Task<EnvironmentDto> GetEnvironmentAsync(HttpClient client, string slug)
    {
        var envs = await client.GetFromJsonAsync<List<EnvironmentDto>>(
            "/api/admin/environments",
            IntegrationTestJson.Options);
        Assert.NotNull(envs);
        var match = envs.SingleOrDefault(e => e.Slug == slug);
        Assert.NotNull(match);
        return match;
    }
}
