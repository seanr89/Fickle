using System.Text.Json;
using FlagService.Sdk;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FlagService.UnitTests.Sdk;

public sealed class LocalFlagClientAndDiTests
{
    private sealed record PaymentConfig(bool Enabled, int TimeoutMs);

    [Fact]
    public void LocalFlagClient_FromDictionary_SupportsAllTypedGettersAndStrictFallbacks()
    {
        IDictionary<string, object?> dict = new Dictionary<string, object?>
        {
            ["flag.on"] = true,
            ["flag.string_bool"] = "true",
            ["app.name"] = "fickle",
            ["app.count"] = 42,
            ["app.float"] = 3.5,
            ["app.rate"] = 0.25,
            ["app.payment"] = new { enabled = true, timeoutMs = 1500 },
            ["app.null"] = null
        };

        var client = LocalFlagClient.FromDictionary(dict);

        Assert.True(client.GetBool("flag.on"));
        Assert.False(client.GetBool("flag.string_bool", defaultValue: false));
        Assert.Equal("fickle", client.GetString("app.name"));
        Assert.Equal(42, client.GetInt("app.count"));
        Assert.Equal(-1, client.GetInt("app.float", -1));
        Assert.Equal(0.25, client.GetDouble("app.rate"));

        var payment = client.GetJson("app.payment", new PaymentConfig(false, 0));
        Assert.True(payment.Enabled);
        Assert.Equal(1500, payment.TimeoutMs);

        var fallback = new PaymentConfig(false, 99);
        Assert.Same(fallback, client.GetJson("app.null", fallback));
        Assert.Equal("default", client.GetString("missing", "default"));
    }

    [Fact]
    public void LocalFlagClient_ReadOnlyDictionaryConstructor_Works()
    {
        IReadOnlyDictionary<string, object?> values = new Dictionary<string, object?>
        {
            ["beta"] = true,
            ["max"] = 5
        };

        var client = new LocalFlagClient(values);

        Assert.True(client.GetBool("beta"));
        Assert.Equal(5, client.GetInt("max"));
    }

    [Fact]
    public void LocalFlagClient_FromJsonFile_LoadsFlatObjectAndSnapshotEnvelope()
    {
        var flatPath = Path.Combine(Path.GetTempPath(), $"fickle-flat-{Guid.NewGuid():N}.json");
        var envelopePath = Path.Combine(Path.GetTempPath(), $"fickle-env-{Guid.NewGuid():N}.json");
        var invalidPath = Path.Combine(Path.GetTempPath(), $"fickle-bad-{Guid.NewGuid():N}.json");

        try
        {
            File.WriteAllText(flatPath, """
            {
              "checkout.enabled": true,
              "checkout.label": "Pay Now",
              "checkout.limit": 3,
              "checkout.tax": 0.0825,
              "checkout.config": { "enabled": true, "timeoutMs": 500 }
            }
            """);

            File.WriteAllText(envelopePath, """
            {
              "environment": "staging",
              "revision": 7,
              "values": {
                "checkout.enabled": false,
                "checkout.limit": 9
              }
            }
            """);

            File.WriteAllText(invalidPath, "[1, 2, 3]");

            var flatClient = LocalFlagClient.FromJsonFile(flatPath);
            Assert.True(flatClient.GetBool("checkout.enabled"));
            Assert.Equal("Pay Now", flatClient.GetString("checkout.label"));
            Assert.Equal(3, flatClient.GetInt("checkout.limit"));
            Assert.Equal(0.0825, flatClient.GetDouble("checkout.tax"));
            Assert.Equal(500, flatClient.GetJson("checkout.config", new PaymentConfig(false, 0)).TimeoutMs);

            var envelopeClient = LocalFlagClient.FromJsonFile(envelopePath);
            Assert.False(envelopeClient.GetBool("checkout.enabled"));
            Assert.Equal(9, envelopeClient.GetInt("checkout.limit"));

            Assert.Throws<JsonException>(() => LocalFlagClient.FromJsonFile(invalidPath));
        }
        finally
        {
            foreach (var path in new[] { flatPath, envelopePath, invalidPath })
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }

    [Fact]
    public void AddFlagService_RegistersSingletonClientInterfaceAndHostedService()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFlagService(options =>
        {
            options.BaseUrl = "https://flags.example.com/";
            options.ApiKey = "cfg_dev_abc123";
            options.PollInterval = TimeSpan.FromSeconds(30);
            options.StartupTimeout = TimeSpan.FromSeconds(2);
            options.FailOpenOnStartup = true;
        });

        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<FlagClientOptions>>().Value;
        Assert.Equal("https://flags.example.com", options.BaseUrl);
        Assert.Equal("cfg_dev_abc123", options.ApiKey);
        Assert.Equal(TimeSpan.FromSeconds(30), options.PollInterval);

        var concrete = provider.GetRequiredService<FlagClient>();
        var iface = provider.GetRequiredService<IFlagClient>();
        var hostedServices = provider.GetServices<IHostedService>().ToList();

        Assert.Same(concrete, iface);
        Assert.Contains(hostedServices, s => ReferenceEquals(s, concrete));
    }

    [Fact]
    public void AddFlagService_InvalidOptions_FailValidation()
    {
        var services = new ServiceCollection();
        services.AddFlagService(options =>
        {
            options.BaseUrl = "";
            options.ApiKey = "";
        });

        using var provider = services.BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IFlagClient>());
    }
}
