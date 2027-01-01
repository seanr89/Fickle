using FlagService.Api.Data;
using FlagService.Api.Data.Entities;
using FlagService.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlagService.UnitTests;

public sealed class ConfigDbContextTests
{
    private static ConfigDbContext CreateInMemoryContext()
    {
        var options = new DbContextOptionsBuilder<ConfigDbContext>()
            .UseInMemoryDatabase($"fickle-db-{Guid.NewGuid()}")
            .Options;
        return new ConfigDbContext(options);
    }

    private static AuditLog NewAuditLog() => new()
    {
        OccurredAt = DateTimeOffset.UtcNow,
        ActorId = "user-1",
        ActorEmail = "dev@company.com",
        EntryKey = "checkout.apple_pay",
        Action = AuditAction.CREATED,
        NewValue = "false",
        Reason = "Initial"
    };

    [Fact]
    public void SaveChanges_AllowsAddingAuditLog_BlocksModifyAndDelete()
    {
        using var db = CreateInMemoryContext();
        var log = NewAuditLog();

        db.AuditLogs.Add(log);
        Assert.Equal(1, db.SaveChanges());

        log.Reason = "tampered";
        Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        Assert.Throws<InvalidOperationException>(() => db.SaveChanges(true));

        db.Entry(log).State = EntityState.Deleted;
        Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        Assert.Throws<InvalidOperationException>(() => db.SaveChanges(false));
    }

    [Fact]
    public async Task SaveChangesAsync_AllowsAddingAuditLog_BlocksModifyAndDelete()
    {
        await using var db = CreateInMemoryContext();
        var log = NewAuditLog();

        db.AuditLogs.Add(log);
        Assert.Equal(1, await db.SaveChangesAsync());

        log.Reason = "tampered";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(true));

        db.Entry(log).State = EntityState.Deleted;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(false));
    }

    [Fact]
    public void Model_SetsConcurrencyTokenOnlyOnConfigOverrideVersion()
    {
        using var db = CreateInMemoryContext();

        var overrideVersion = db.Model
            .FindEntityType(typeof(ConfigOverride))!
            .FindProperty(nameof(ConfigOverride.Version))!;
        Assert.True(overrideVersion.IsConcurrencyToken);

        var environmentRevision = db.Model
            .FindEntityType(typeof(ConfigEnvironment))!
            .FindProperty(nameof(ConfigEnvironment.Revision))!;
        Assert.False(environmentRevision.IsConcurrencyToken);
    }

    [Fact]
    public async Task DatabaseSeeder_SeedsDefaultEnvironmentsIdempotently()
    {
        await using var db = CreateInMemoryContext();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [DatabaseSeeder.SeedConfigKey] = "true" })
            .Build();

        var seeded = await DatabaseSeeder.SeedAsync(db, config, NullLogger.Instance);
        Assert.Equal(3, seeded);

        var envs = await db.Environments.OrderBy(e => e.Slug).ToListAsync();
        Assert.Collection(envs,
            dev =>
            {
                Assert.Equal("dev", dev.Slug);
                Assert.False(dev.IsProtected);
            },
            prod =>
            {
                Assert.Equal("prod", prod.Slug);
                Assert.True(prod.IsProtected);
            },
            staging =>
            {
                Assert.Equal("staging", staging.Slug);
                Assert.False(staging.IsProtected);
            });

        // Second run is a no-op
        Assert.Equal(0, await DatabaseSeeder.SeedAsync(db, config, NullLogger.Instance));
    }

    [Fact]
    public async Task DatabaseSeeder_SkipsWhenDisabledByConfig()
    {
        await using var db = CreateInMemoryContext();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [DatabaseSeeder.SeedConfigKey] = "false" })
            .Build();

        var seeded = await DatabaseSeeder.SeedAsync(db, config, NullLogger.Instance);
        Assert.Equal(0, seeded);
        Assert.Empty(await db.Environments.ToListAsync());
    }
}
