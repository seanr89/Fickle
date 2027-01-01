using System.Text.Json;
using FlagService.Api.Data;
using FlagService.Api.Data.Entities;
using FlagService.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace FlagService.UnitTests;

public sealed class SnapshotBuilderTests
{
    private static ConfigDbContext CreateInMemoryContext()
    {
        var options = new DbContextOptionsBuilder<ConfigDbContext>()
            .UseInMemoryDatabase($"fickle-snapshot-{Guid.NewGuid()}")
            .Options;
        return new ConfigDbContext(options);
    }

    [Fact]
    public async Task BuildAsync_AppliesOverrideOverDefault_ExcludesArchivedAndOtherEnvs()
    {
        await using var db = CreateInMemoryContext();

        var devEnv = new ConfigEnvironment
        {
            Id = Guid.NewGuid(),
            Slug = "dev",
            Name = "Development",
            IsProtected = false,
            Revision = 43,
            CreatedAt = DateTimeOffset.UtcNow
        };
        var prodEnv = new ConfigEnvironment
        {
            Id = Guid.NewGuid(),
            Slug = "prod",
            Name = "Production",
            IsProtected = true,
            Revision = 7,
            CreatedAt = DateTimeOffset.UtcNow
        };

        var boolEntry = new ConfigEntry
        {
            Id = Guid.NewGuid(),
            Key = "checkout.apple_pay",
            Kind = ConfigKind.Flag,
            ValueType = ConfigValueType.Boolean,
            DefaultValue = "false",
            Description = "Apple pay",
            CreatedAt = DateTimeOffset.UtcNow
        };
        var numberEntry = new ConfigEntry
        {
            Id = Guid.NewGuid(),
            Key = "billing.retry_limit",
            Kind = ConfigKind.Config,
            ValueType = ConfigValueType.Number,
            DefaultValue = "3",
            Description = "Retry limit",
            CreatedAt = DateTimeOffset.UtcNow
        };
        var jsonEntry = new ConfigEntry
        {
            Id = Guid.NewGuid(),
            Key = "ui.banner",
            Kind = ConfigKind.Config,
            ValueType = ConfigValueType.Json,
            DefaultValue = "{\"text\":\"hello\",\"enabled\":true}",
            Description = "Banner",
            CreatedAt = DateTimeOffset.UtcNow
        };
        var archivedEntry = new ConfigEntry
        {
            Id = Guid.NewGuid(),
            Key = "legacy.feature",
            Kind = ConfigKind.Flag,
            ValueType = ConfigValueType.Boolean,
            DefaultValue = "true",
            Description = "Archived",
            ArchivedAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow
        };

        db.Environments.AddRange(devEnv, prodEnv);
        db.Entries.AddRange(boolEntry, numberEntry, jsonEntry, archivedEntry);
        db.Overrides.AddRange(
            new ConfigOverride
            {
                EntryId = boolEntry.Id,
                EnvironmentId = devEnv.Id,
                Value = "true",
                Version = 2,
                UpdatedAt = DateTimeOffset.UtcNow,
                UpdatedBy = "alex@company.com"
            },
            new ConfigOverride
            {
                EntryId = numberEntry.Id,
                EnvironmentId = prodEnv.Id,
                Value = "10",
                Version = 1,
                UpdatedAt = DateTimeOffset.UtcNow,
                UpdatedBy = "admin@company.com"
            },
            new ConfigOverride
            {
                EntryId = archivedEntry.Id,
                EnvironmentId = devEnv.Id,
                Value = "false",
                Version = 1,
                UpdatedAt = DateTimeOffset.UtcNow,
                UpdatedBy = "alex@company.com"
            });
        await db.SaveChangesAsync();

        var builder = new SnapshotBuilder(db);
        var snapshot = await builder.BuildAsync(devEnv.Id);

        Assert.NotNull(snapshot);
        Assert.Equal(devEnv.Id, snapshot.EnvironmentId);
        Assert.Equal("dev", snapshot.EnvironmentSlug);
        Assert.Equal(43, snapshot.Revision);
        Assert.Equal("\"43\"", snapshot.ETag);

        using var doc = JsonDocument.Parse(snapshot.Utf8JsonBytes);
        var root = doc.RootElement;
        Assert.Equal("dev", root.GetProperty("environment").GetString());
        Assert.Equal(43, root.GetProperty("revision").GetInt64());

        var values = root.GetProperty("values");
        Assert.Equal(3, values.EnumerateObject().Count());
        // Overridden in dev (raw boolean, NOT escaped string)
        Assert.Equal(JsonValueKind.True, values.GetProperty("checkout.apple_pay").ValueKind);
        // Inherits default because prod override must not bleed into dev
        Assert.Equal(3, values.GetProperty("billing.retry_limit").GetInt32());
        // Raw JSON object without double-serialization
        var banner = values.GetProperty("ui.banner");
        Assert.Equal(JsonValueKind.Object, banner.ValueKind);
        Assert.Equal("hello", banner.GetProperty("text").GetString());
        Assert.True(banner.GetProperty("enabled").GetBoolean());
        // Archived entry excluded
        Assert.False(values.TryGetProperty("legacy.feature", out _));
    }

    [Fact]
    public async Task BuildAsync_ReturnsNull_WhenEnvironmentDoesNotExist()
    {
        await using var db = CreateInMemoryContext();
        var builder = new SnapshotBuilder(db);
        var snapshot = await builder.BuildAsync(Guid.NewGuid());
        Assert.Null(snapshot);
    }

    [Fact]
    public void Serialize_EmptyEntries_ProducesValidCompactJsonAndQuotedETag()
    {
        var envId = Guid.NewGuid();
        var snapshot = SnapshotBuilder.Serialize(envId, "staging", 1, []);
        Assert.Equal("\"1\"", snapshot.ETag);
        Assert.Equal(
            "{\"environment\":\"staging\",\"revision\":1,\"values\":{}}",
            System.Text.Encoding.UTF8.GetString(snapshot.Utf8JsonBytes.Span));
    }

    [Fact]
    public void BuildQuery_TranslatesToSinglePostgresLeftJoinQuery()
    {
        var options = new DbContextOptionsBuilder<ConfigDbContext>()
            .UseNpgsql("Host=localhost;Database=fickle;Username=fickle;Password=unused")
            .Options;
        using var db = new ConfigDbContext(options);

        var sql = SnapshotBuilder.BuildQuery(db, Guid.NewGuid()).ToQueryString();
        Assert.Contains("LEFT JOIN", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("archived_at IS NULL", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("environments", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("config_entries", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("config_overrides", sql, StringComparison.OrdinalIgnoreCase);
    }
}
