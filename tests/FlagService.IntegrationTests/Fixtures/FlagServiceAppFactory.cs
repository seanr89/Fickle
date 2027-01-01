using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlagService.Api.Auth;
using FlagService.Api.Cache;
using FlagService.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlagService.IntegrationTests.Fixtures;

public static class IntegrationTestJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
}

public sealed class FlagServiceAppFactory(
    string connectionString,
    bool listenerEnabled = true,
    bool disableAuth = false)
    : WebApplicationFactory<Program>
{
    public SqlCommandTestInterceptor SqlInterceptor { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
        builder.UseSetting("Database:MigrateOnStartup", "false");
        builder.UseSetting("Database:SeedOnStartup", "false");
        builder.UseSetting("Auth:DisableAuth", disableAuth ? "true" : "false");
        builder.UseSetting("Auth:UseDevPersona", "true");
        builder.UseSetting("Listener:Enabled", listenerEnabled ? "true" : "false");

        // Keep integration test suites from hitting per-IP rate limits during rapid logins/mutations.
        builder.UseSetting("RateLimiting:SdkPermitsPerSecond", "1000");
        builder.UseSetting("RateLimiting:SdkBurstLimit", "2000");
        builder.UseSetting("RateLimiting:AdminPermitsPerMinute", "5000");
        builder.UseSetting("RateLimiting:AuthPermitsPerMinute", "1000");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<ConfigDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<ConfigDbContext>>();

            services.AddDbContext<ConfigDbContext>(options =>
                options.UseNpgsql(connectionString)
                    .AddInterceptors(SqlInterceptor));
        });
    }

    public void ClearCaches()
    {
        var snapshotCache = Services.GetRequiredService<SnapshotCache>();
        var apiKeyCache = Services.GetRequiredService<ApiKeyCache>();
        snapshotCache.ClearAll();
        apiKeyCache.ClearAll();
        SqlInterceptor.ResetCount();
        SqlInterceptor.ClearFault();
    }

    public async Task WaitForReadyAsync(TimeSpan? timeout = null)
    {
        var deadline = DateTimeOffset.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        using var client = CreateClient();

        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                using var response = await client.GetAsync("/health/ready");
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    return;
                }
            }
            catch
            {
                // Retry until deadline while host/listener finishes connecting.
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("Timed out waiting for /health/ready to return 200 OK.");
    }

    public async Task<HttpClient> CreateAuthenticatedClientAsync(
        string role,
        string? email = null,
        bool attachCsrfHeader = true)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = true,
            AllowAutoRedirect = false
        });

        await client.LoginAsDevPersonaAsync(role, email, attachCsrfHeader);
        return client;
    }

    public HttpClient CreateAnonymousClient() =>
        CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = false,
            AllowAutoRedirect = false
        });
}

public static class HttpClientAuthExtensions
{
    public static async Task<AuthUserDto> LoginAsDevPersonaAsync(
        this HttpClient client,
        string role,
        string? email = null,
        bool attachCsrfHeader = true)
    {
        var resolvedEmail = email ?? $"{role.ToLowerInvariant()}@fickle.local";
        using var response = await client.PostAsJsonAsync(
            "/api/auth/dev-login",
            new DevLoginRequest(resolvedEmail, role),
            IntegrationTestJson.Options);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var user = await response.Content.ReadFromJsonAsync<AuthUserDto>(IntegrationTestJson.Options);
        Assert.NotNull(user);
        Assert.False(string.IsNullOrWhiteSpace(user.CsrfToken));

        client.DefaultRequestHeaders.Remove(CsrfValidationFilter.CsrfHeaderName);
        if (attachCsrfHeader)
        {
            client.DefaultRequestHeaders.Add(CsrfValidationFilter.CsrfHeaderName, user.CsrfToken);
        }

        return user;
    }

    public static async Task<JsonElement> ReadJsonElementAsync(this HttpResponseMessage response)
    {
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var doc = await JsonDocument.ParseAsync(stream);
        return doc.RootElement.Clone();
    }

    public static async Task<JsonElement> AssertProblemDetailsAsync(
        this HttpResponseMessage response,
        HttpStatusCode expectedStatus)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var problem = await response.ReadJsonElementAsync();
        Assert.Equal((int)expectedStatus, problem.GetProperty("status").GetInt32());
        return problem;
    }
}
