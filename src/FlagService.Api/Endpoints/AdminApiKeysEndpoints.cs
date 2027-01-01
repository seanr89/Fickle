using FlagService.Api.Auth;
using FlagService.Api.Cache;
using FlagService.Api.Data;
using FlagService.Api.Data.Entities;
using FlagService.Api.Observability;
using Microsoft.EntityFrameworkCore;

namespace FlagService.Api.Endpoints;

public static class AdminApiKeysEndpoints
{
    public static RouteGroupBuilder MapAdminApiKeysEndpoints(this RouteGroupBuilder group)
    {
        var apiKeys = group.MapGroup("/api-keys")
            .RequireAuthorization(RolePolicies.Admin);

        apiKeys.MapGet("", async (
            string? env,
            ConfigDbContext dbContext,
            CancellationToken cancellationToken) =>
        {
            var query = dbContext.ApiKeys
                .AsNoTracking()
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(env))
            {
                var slug = env.Trim();
                query = query.Where(k => k.Environment.Slug == slug);
            }

            // Explicitly project metadata only; never expose KeyHash.
            var items = await query
                .OrderByDescending(k => k.CreatedAt)
                .Select(k => new ApiKeyDto(
                    k.Id,
                    k.EnvironmentId,
                    k.Environment.Slug,
                    k.Label,
                    k.KeyPrefix,
                    k.CreatedAt,
                    k.LastUsedAt,
                    k.RevokedAt))
                .ToListAsync(cancellationToken);

            return Results.Ok(items);
        });

        apiKeys.MapPost("", async (
            CreateApiKeyRequest request,
            ConfigDbContext dbContext,
            FlagServiceMetrics metrics,
            CancellationToken cancellationToken) =>
        {
            var slug = request.EnvironmentSlug?.Trim();
            if (string.IsNullOrWhiteSpace(slug))
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: "environmentSlug is required.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var label = request.Label?.Trim();
            if (string.IsNullOrWhiteSpace(label))
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: "API key label is required.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            if (label.Length > 120)
            {
                return Results.Problem(
                    title: "Validation failed",
                    detail: "API key label must be 120 characters or fewer.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var env = await dbContext.Environments
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Slug == slug, cancellationToken);

            if (env is null)
            {
                return Results.Problem(
                    title: "Not Found",
                    detail: $"Environment '{slug}' was not found.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            var generated = ApiKeyHasher.Generate(env.Slug);
            var entity = new ApiKey
            {
                Id = Guid.NewGuid(),
                EnvironmentId = env.Id,
                Label = label,
                KeyPrefix = generated.KeyPrefix,
                KeyHash = generated.KeyHash,
                CreatedAt = DateTimeOffset.UtcNow
            };

            dbContext.ApiKeys.Add(entity);
            await dbContext.SaveChangesAsync(cancellationToken);

            metrics.RecordAdminMutation("API_KEY_CREATED", env.Slug);

            var response = new CreateApiKeyResponseDto(
                entity.Id,
                env.Id,
                env.Slug,
                entity.Label,
                entity.KeyPrefix,
                entity.CreatedAt,
                generated.RawKey);

            return Results.Created($"/api/admin/api-keys/{entity.Id}", response);
        });

        apiKeys.MapDelete("/{id:guid}", async (
            Guid id,
            ConfigDbContext dbContext,
            ApiKeyCache apiKeyCache,
            FlagServiceMetrics metrics,
            CancellationToken cancellationToken) =>
        {
            var apiKey = await dbContext.ApiKeys
                .Include(k => k.Environment)
                .FirstOrDefaultAsync(k => k.Id == id, cancellationToken);

            if (apiKey is null)
            {
                return Results.Problem(
                    title: "Not Found",
                    detail: $"API key '{id}' was not found.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            var alreadyRevoked = apiKey.RevokedAt.HasValue;
            await using (var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken))
            {
                if (!alreadyRevoked)
                {
                    apiKey.RevokedAt = DateTimeOffset.UtcNow;
                    await dbContext.SaveChangesAsync(cancellationToken);
                }

                await AdminDatabaseHelpers.NotifyApiKeyRevokedAsync(
                    dbContext, apiKey.KeyHash, cancellationToken);

                await transaction.CommitAsync(cancellationToken);
            }

            apiKeyCache.Evict(apiKey.KeyHash);

            if (!alreadyRevoked)
            {
                metrics.RecordAdminMutation("API_KEY_REVOKED", apiKey.Environment.Slug);
            }

            return Results.NoContent();
        });

        return group;
    }
}
