using System.Globalization;
using System.Threading.RateLimiting;
using FlagService.Api.Auth;
using Microsoft.AspNetCore.RateLimiting;

namespace FlagService.Api.Observability;

public static class RateLimitPolicies
{
    public const string SdkSnapshot = "sdk-snapshot";
    public const string Admin = "admin";
    public const string Auth = "auth";

    public static void Configure(RateLimiterOptions options, IConfiguration configuration)
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = async (context, cancellationToken) =>
        {
            var httpContext = context.HttpContext;
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            {
                httpContext.Response.Headers.RetryAfter =
                    ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            }

            httpContext.Response.ContentType = "application/problem+json";
            await Results.Problem(
                title: "Too Many Requests",
                detail: "Rate limit exceeded. Please retry later.",
                statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(httpContext);
        };

        var sdkTokensPerSecond = Math.Max(1, configuration.GetValue("RateLimiting:SdkPermitsPerSecond", 200));
        var sdkBurstLimit = Math.Max(sdkTokensPerSecond, configuration.GetValue("RateLimiting:SdkBurstLimit", 400));
        var adminPermitsPerMinute = Math.Max(1, configuration.GetValue("RateLimiting:AdminPermitsPerMinute", 300));
        var authPermitsPerMinute = Math.Max(1, configuration.GetValue("RateLimiting:AuthPermitsPerMinute", 60));

        options.AddPolicy(SdkSnapshot, httpContext =>
        {
            // Partition by SHA-256 hash of X-Api-Key (never store raw API key in memory keys).
            var partitionKey = httpContext.Request.Headers.TryGetValue(ApiKeyAuthFilter.ApiKeyHeaderName, out var values) &&
                               values.Count == 1 &&
                               !string.IsNullOrEmpty(values[0])
                ? $"key:{ApiKeyHasher.ComputeHash(values[0]!)}"
                : $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

            return RateLimitPartition.GetTokenBucketLimiter(partitionKey, _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = sdkBurstLimit,
                TokensPerPeriod = sdkTokensPerSecond,
                ReplenishmentPeriod = TimeSpan.FromSeconds(1),
                QueueLimit = 0,
                AutoReplenishment = true
            });
        });

        options.AddPolicy(Admin, httpContext =>
        {
            var userId = httpContext.User.Identity?.IsAuthenticated == true
                ? $"user:{RolePolicies.GetActor(httpContext.User).Id}"
                : $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

            return RateLimitPartition.GetFixedWindowLimiter(userId, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = adminPermitsPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            });
        });

        options.AddPolicy(Auth, httpContext =>
        {
            var partitionKey = $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

            return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = authPermitsPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            });
        });
    }
}
