using FlagService.Api.Cache;
using FlagService.Api.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace FlagService.Api.Observability;

public sealed class ListenerHealthCheck(
    ConfigDbContext dbContext,
    SnapshotInvalidationListener listener,
    IConfiguration configuration,
    ILogger<ListenerHealthCheck> logger) : IHealthCheck
{
    public const string ListenerEnabledConfigKey = "Listener:Enabled";

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        bool dbConnected;
        try
        {
            dbConnected = await dbContext.Database.CanConnectAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Readiness check failed: unable to connect to PostgreSQL.");
            dbConnected = false;
        }

        var listenerEnabled = configuration.GetValue(ListenerEnabledConfigKey, true);
        var listenerReady = !listenerEnabled || listener.IsListening;

        var data = new Dictionary<string, object>
        {
            ["database"] = dbConnected,
            ["listenerEnabled"] = listenerEnabled,
            ["listenerListening"] = listener.IsListening
        };

        if (dbConnected && listenerReady)
        {
            return HealthCheckResult.Healthy("Database connected and invalidation listener ready.", data);
        }

        if (!dbConnected)
        {
            return HealthCheckResult.Unhealthy("Database connectivity check failed.", data: data);
        }

        return HealthCheckResult.Unhealthy("PostgreSQL LISTEN invalidation socket is not active.", data: data);
    }
}
