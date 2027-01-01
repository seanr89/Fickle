using FlagService.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;

namespace FlagService.IntegrationTests.Fixtures;

[CollectionDefinition(Name)]
public sealed class PostgresIntegrationCollection : ICollectionFixture<PostgresContainerFixture>
{
    public const string Name = "PostgresIntegration";
}

public sealed class PostgresContainerFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("fickle_test")
        .WithUsername("fickle")
        .WithPassword("fickle_test_password")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await using var dbContext = CreateDbContext();
        await dbContext.Database.MigrateAsync();
        await SeedDefaultEnvironmentsAsync(dbContext);
    }

    public async Task DisposeAsync()
    {
        await _container.DisposeAsync();
    }

    public ConfigDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<ConfigDbContext>()
            .UseNpgsql(ConnectionString)
            .Options;

        return new ConfigDbContext(options);
    }

    public async Task<NpgsqlConnection> OpenRawConnectionAsync(CancellationToken cancellationToken = default)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    /// <summary>
    /// Truncates all application tables (bypassing row-level DELETE triggers on audit_logs)
    /// and re-seeds the default dev, staging, and prod environments.
    /// </summary>
    public async Task ResetAndSeedAsync(CancellationToken cancellationToken = default)
    {
        await using (var connection = await OpenRawConnectionAsync(cancellationToken))
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                TRUNCATE TABLE config_overrides, api_keys, audit_logs, config_entries, environments
                RESTART IDENTITY CASCADE;
                """;
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var dbContext = CreateDbContext();
        await SeedDefaultEnvironmentsAsync(dbContext, cancellationToken);
    }

    private static async Task SeedDefaultEnvironmentsAsync(
        ConfigDbContext dbContext,
        CancellationToken cancellationToken = default)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DatabaseSeeder.SeedConfigKey] = "true"
            })
            .Build();

        await DatabaseSeeder.SeedAsync(dbContext, config, NullLogger.Instance, cancellationToken);
    }
}
