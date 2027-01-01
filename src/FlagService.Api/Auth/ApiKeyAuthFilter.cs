using FlagService.Api.Cache;
using FlagService.Api.Data;
using FlagService.Api.Observability;
using Microsoft.EntityFrameworkCore;

namespace FlagService.Api.Auth;

public sealed class ApiKeyAuthFilter(
    ApiKeyCache apiKeyCache,
    ApiKeyUsageFlusher usageFlusher,
    ConfigDbContext dbContext,
    FlagServiceMetrics metrics) : IEndpointFilter
{
    public const string ApiKeyHeaderName = "X-Api-Key";
    public const string EnvironmentIdItemKey = "EnvironmentId";
    public const string EnvironmentSlugItemKey = "EnvironmentSlug";

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var httpContext = context.HttpContext;
        if (!httpContext.Request.Headers.TryGetValue(ApiKeyHeaderName, out var headerValues) ||
            headerValues.Count != 1)
        {
            metrics.RecordSnapshotRequest(StatusCodes.Status401Unauthorized, "unknown");
            return Results.Problem(
                title: "Unauthorized",
                detail: $"Missing or invalid {ApiKeyHeaderName} header.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var rawKey = headerValues[0];
        if (!ApiKeyHasher.IsValidFormat(rawKey))
        {
            metrics.RecordSnapshotRequest(StatusCodes.Status401Unauthorized, "unknown");
            return Results.Problem(
                title: "Unauthorized",
                detail: "API key format is invalid.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var keyHash = ApiKeyHasher.ComputeHash(rawKey!);

        if (!apiKeyCache.TryGet(keyHash, out var cached) || cached is null)
        {
            cached = await dbContext.ApiKeys
                .AsNoTracking()
                .Where(k => k.KeyHash == keyHash && k.RevokedAt == null)
                .Select(k => new CachedApiKey(k.Id, k.EnvironmentId, k.Environment.Slug, k.KeyHash))
                .FirstOrDefaultAsync(httpContext.RequestAborted);

            if (cached is null)
            {
                metrics.RecordSnapshotRequest(StatusCodes.Status401Unauthorized, "unknown");
                return Results.Problem(
                    title: "Unauthorized",
                    detail: "API key is invalid or has been revoked.",
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            apiKeyCache.Set(cached);
        }

        usageFlusher.Touch(cached.ApiKeyId, DateTimeOffset.UtcNow);
        httpContext.Items[EnvironmentIdItemKey] = cached.EnvironmentId;
        httpContext.Items[EnvironmentSlugItemKey] = cached.EnvironmentSlug;

        return await next(context);
    }
}
