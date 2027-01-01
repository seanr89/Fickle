using System.Diagnostics;
using FlagService.Api.Auth;
using FlagService.Api.Cache;
using FlagService.Api.Domain;
using FlagService.Api.Observability;

namespace FlagService.Api.Endpoints;

public static class SdkSnapshotEndpoints
{
    public static IEndpointRouteBuilder MapSdkSnapshotEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/sdk/snapshot", async (
            HttpContext httpContext,
            SnapshotCache snapshotCache,
            SnapshotBuilder snapshotBuilder,
            FlagServiceMetrics metrics) =>
        {
            var environmentId = (Guid)httpContext.Items[ApiKeyAuthFilter.EnvironmentIdItemKey]!;
            var environmentSlug = (string)httpContext.Items[ApiKeyAuthFilter.EnvironmentSlugItemKey]!;

            var loadedFromDb = false;
            var snapshot = await snapshotCache.GetOrLoadAsync(
                environmentId,
                async ct =>
                {
                    loadedFromDb = true;
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        return await snapshotBuilder.BuildAsync(environmentId, ct);
                    }
                    finally
                    {
                        sw.Stop();
                        metrics.RecordSnapshotBuildDuration(environmentSlug, sw.Elapsed.TotalMilliseconds);
                    }
                },
                httpContext.RequestAborted);

            if (loadedFromDb)
            {
                metrics.RecordCacheMiss(environmentSlug);
            }
            else
            {
                metrics.RecordCacheHit(environmentSlug);
            }

            if (snapshot is null)
            {
                return Results.Problem(
                    title: "Not Found",
                    detail: "Environment snapshot was not found.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            httpContext.Response.Headers.ETag = snapshot.ETag;
            httpContext.Response.Headers.CacheControl = "private, no-cache";

            if (ETagMatcher.Matches(httpContext.Request.Headers.IfNoneMatch, snapshot.ETag))
            {
                metrics.RecordSnapshotRequest(StatusCodes.Status304NotModified, environmentSlug);
                return Results.StatusCode(StatusCodes.Status304NotModified);
            }

            httpContext.Response.StatusCode = StatusCodes.Status200OK;
            httpContext.Response.ContentType = "application/json; charset=utf-8";
            httpContext.Response.ContentLength = snapshot.Utf8JsonBytes.Length;
            await httpContext.Response.BodyWriter.WriteAsync(snapshot.Utf8JsonBytes, httpContext.RequestAborted);

            metrics.RecordSnapshotRequest(StatusCodes.Status200OK, environmentSlug);
            return Results.Empty;
        })
        .AddEndpointFilter<ApiKeyAuthFilter>()
        .RequireRateLimiting(RateLimitPolicies.SdkSnapshot)
        .AllowAnonymous();

        return app;
    }
}
