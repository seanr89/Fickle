using FlagService.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace FlagService.Api.Data;

public static class DatabaseSeeder
{
    public const string SeedConfigKey = "SeedDefaultEnvironments";

    public static async Task<int> SeedAsync(
        ConfigDbContext dbContext,
        IConfiguration configuration,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        if (!configuration.GetValue(SeedConfigKey, true))
        {
            logger.LogInformation("Default environment seeding skipped ({ConfigKey} = false).", SeedConfigKey);
            return 0;
        }

        if (await dbContext.Environments.AnyAsync(cancellationToken))
        {
            return 0;
        }

        var now = DateTimeOffset.UtcNow;
        var defaults = new[]
        {
            new ConfigEnvironment
            {
                Id = Guid.NewGuid(),
                Slug = "dev",
                Name = "Development",
                IsProtected = false,
                Revision = 1,
                CreatedAt = now
            },
            new ConfigEnvironment
            {
                Id = Guid.NewGuid(),
                Slug = "staging",
                Name = "Staging",
                IsProtected = false,
                Revision = 1,
                CreatedAt = now
            },
            new ConfigEnvironment
            {
                Id = Guid.NewGuid(),
                Slug = "prod",
                Name = "Production",
                IsProtected = true,
                Revision = 1,
                CreatedAt = now
            }
        };

        dbContext.Environments.AddRange(defaults);
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Seeded {Count} default environments (dev, staging, prod).", defaults.Length);
        return defaults.Length;
    }
}
