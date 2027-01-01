using System.Diagnostics.Metrics;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlagService.Api.Domain;
using FlagService.Api.Endpoints;
using FlagService.Api.Observability;
using Microsoft.Extensions.DependencyInjection;

namespace FlagService.UnitTests.Api;

public sealed class MetricsAndSerializationTests
{
    [Fact]
    public void FlagServiceMetrics_EmitsAllExpectedInstruments()
    {
        var services = new ServiceCollection();
        services.AddMetrics();
        services.AddSingleton<FlagServiceMetrics>();
        using var provider = services.BuildServiceProvider();

        var metrics = provider.GetRequiredService<FlagServiceMetrics>();
        var recorded = new List<(string Name, double Value, Dictionary<string, object?> Tags)>();

        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == FlagServiceMetrics.MeterName)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
        {
            var dict = new Dictionary<string, object?>();
            foreach (var tag in tags)
            {
                dict[tag.Key] = tag.Value;
            }
            recorded.Add((instrument.Name, measurement, dict));
        });
        listener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) =>
        {
            var dict = new Dictionary<string, object?>();
            foreach (var tag in tags)
            {
                dict[tag.Key] = tag.Value;
            }
            recorded.Add((instrument.Name, measurement, dict));
        });
        listener.Start();

        metrics.RecordSnapshotRequest(200, "prod");
        metrics.RecordCacheHit("prod");
        metrics.RecordCacheMiss("dev");
        metrics.RecordAdminMutation("OVERRIDE_SET", "prod");
        metrics.RecordSnapshotBuildDuration("dev", 12.5);

        Assert.Contains(recorded, r =>
            r.Name == "sdk_snapshot_requests_total" &&
            r.Value == 1 &&
            Equals(r.Tags["status"], "200") &&
            Equals(r.Tags["env"], "prod"));

        Assert.Contains(recorded, r =>
            r.Name == "snapshot_cache_hits_total" &&
            Equals(r.Tags["env"], "prod"));

        Assert.Contains(recorded, r =>
            r.Name == "snapshot_cache_misses_total" &&
            Equals(r.Tags["env"], "dev"));

        Assert.Contains(recorded, r =>
            r.Name == "admin_mutations_total" &&
            Equals(r.Tags["action"], "OVERRIDE_SET") &&
            Equals(r.Tags["env"], "prod"));

        Assert.Contains(recorded, r =>
            r.Name == "snapshot_build_duration_ms" &&
            Math.Abs(r.Value - 12.5) < 0.001 &&
            Equals(r.Tags["env"], "dev"));
    }

    [Fact]
    public void MatrixEntryDto_SerializesEnumsAsStringsAndEmbedsRawJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());

        var entry = new MatrixEntryDto(
            Guid.NewGuid(),
            "checkout.apple_pay_enabled",
            ConfigKind.Flag,
            ConfigValueType.Boolean,
            JsonElementHelper.ParseRaw("false"),
            "Enables Apple Pay",
            null,
            new Dictionary<string, OverrideDto?>
            {
                ["dev"] = new OverrideDto(
                    JsonElementHelper.ParseRaw("true"),
                    2,
                    "dev@example.com",
                    DateTimeOffset.Parse("2027-01-01T00:00:00Z")),
                ["prod"] = null
            });

        var json = JsonSerializer.Serialize(entry, options);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("Flag", root.GetProperty("kind").GetString());
        Assert.Equal("Boolean", root.GetProperty("valueType").GetString());
        Assert.Equal(JsonValueKind.False, root.GetProperty("defaultValue").ValueKind);
        Assert.Equal(JsonValueKind.True, root.GetProperty("overrides").GetProperty("dev").GetProperty("value").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("overrides").GetProperty("prod").ValueKind);
    }

    [Fact]
    public void UpdateEntryRequest_DistinguishesOmittedDefaultValueFromExplicitNull()
    {
        var omitted = JsonSerializer.Deserialize<UpdateEntryRequest>(
            """{"description":"Updated"}""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        var explicitNull = JsonSerializer.Deserialize<UpdateEntryRequest>(
            """{"defaultValue":null}""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        Assert.Equal(JsonValueKind.Undefined, omitted.DefaultValue.ValueKind);
        Assert.Equal(JsonValueKind.Null, explicitNull.DefaultValue.ValueKind);
    }

    [Theory]
    [InlineData("""{"a": 1, "b": 2}""", """{"b":2,"a":1}""", true)]
    [InlineData("""{"outer": {"x": true, "y": [1, 2]}}""", """{"outer":{"y":[1,2],"x":true}}""", true)]
    [InlineData("""{"arr": [1, 2]}""", """{"arr": [2, 1]}""", false)]
    [InlineData("""{"a": 1}""", """{"a": 2}""", false)]
    [InlineData("""{"a": 1}""", """{"a": "1"}""", false)]
    [InlineData("true", "true", true)]
    [InlineData("true", "false", false)]
    [InlineData("42", "42", true)]
    [InlineData("42.0", "42", true)]
    public void AreJsonValuesEqual_ComparesStructurallyIgnoringWhitespaceAndKeyOrder(
        string jsonA,
        string jsonB,
        bool expected)
    {
        Assert.Equal(expected, JsonElementHelper.AreJsonValuesEqual(jsonA, jsonB));
    }
}
