using FlagService.Api.Auth;
using FlagService.Api.Data;
using FlagService.Api.Data.Entities;
using FlagService.Api.Domain;
using FlagService.Api.Observability;
using Microsoft.EntityFrameworkCore;

namespace FlagService.Api.Endpoints;

public static class AdminEnvironmentsEndpoints
{
    public static RouteGroupBuilder MapAdminEnvironmentsEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/environments", async (ConfigDbContext dbContext, CancellationToken cancellationToken) =>
        {
            var environments = await dbContext.Environments
                .AsNoTracking()
                .OrderBy(e => e.CreatedAt)
                .ThenBy(e => e.Slug)
                .Select(e => new EnvironmentDto(e.Id, e.Slug, e.Name, e.IsProtected, e.Revision, e.CreatedAt))
                .ToListAsync(cancellationToken);

            return Results.Ok(environments);
        });

        group.MapPost("/environments", async (
            CreateEnvironmentRequest request,
            ConfigDbContext dbContext,
            FlagServiceMetrics metrics,
            CancellationToken cancellationToken) =>
        {
            var slug = request.Slug?.Trim();
            if (!KeyValidator.IsValidEnvironmentSlug(slug))
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: "Environment slug must match ^[a-z0-9][a-z0-9-]{1,31}$.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var name = request.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: "Environment name is required.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var exists = await dbContext.Environments
                .AsNoTracking()
                .AnyAsync(e => e.Slug == slug, cancellationToken);

            if (exists)
            {
                return Results.Problem(
                    title: "Conflict",
                    detail: $"Environment '{slug}' already exists.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            var env = new ConfigEnvironment
            {
                Id = Guid.NewGuid(),
                Slug = slug!,
                Name = name,
                IsProtected = request.IsProtected,
                Revision = 1,
                CreatedAt = DateTimeOffset.UtcNow
            };

            dbContext.Environments.Add(env);
            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (AdminDatabaseHelpers.IsUniqueViolation(ex))
            {
                return Results.Problem(
                    title: "Conflict",
                    detail: $"Environment '{slug}' already exists.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            metrics.RecordAdminMutation("ENVIRONMENT_CREATED", env.Slug);

            var dto = new EnvironmentDto(env.Id, env.Slug, env.Name, env.IsProtected, env.Revision, env.CreatedAt);
            return Results.Created($"/api/admin/environments/{env.Slug}", dto);
        })
        .RequireAuthorization(RolePolicies.Admin);

        group.MapPatch("/environments/{slug}", async (
            string slug,
            UpdateEnvironmentRequest request,
            ConfigDbContext dbContext,
            FlagServiceMetrics metrics,
            CancellationToken cancellationToken) =>
        {
            var env = await dbContext.Environments
                .FirstOrDefaultAsync(e => e.Slug == slug, cancellationToken);

            if (env is null)
            {
                return Results.Problem(
                    title: "Not Found",
                    detail: $"Environment '{slug}' was not found.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            if (request.Name is not null)
            {
                var trimmedName = request.Name.Trim();
                if (string.IsNullOrWhiteSpace(trimmedName))
                {
                    return Results.Problem(
                        title: "Validation failed",
                        detail: "Environment name cannot be empty.",
                        statusCode: StatusCodes.Status400BadRequest);
                }
                env.Name = trimmedName;
            }

            if (request.IsProtected.HasValue)
            {
                env.IsProtected = request.IsProtected.Value;
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            metrics.RecordAdminMutation("ENVIRONMENT_UPDATED", env.Slug);

            return Results.Ok(new EnvironmentDto(env.Id, env.Slug, env.Name, env.IsProtected, env.Revision, env.CreatedAt));
        })
        .RequireAuthorization(RolePolicies.Admin);

        return group;
    }
}
