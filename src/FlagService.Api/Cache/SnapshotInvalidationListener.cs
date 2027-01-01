using Npgsql;

namespace FlagService.Api.Cache;

public sealed class SnapshotInvalidationListener(
    IConfiguration configuration,
    SnapshotCache snapshotCache,
    ApiKeyCache apiKeyCache,
    ILogger<SnapshotInvalidationListener> logger) : BackgroundService
{
    public const string EnvChangedChannel = "env_changed";
    public const string ApiKeyRevokedChannel = "api_key_revoked";

    public static readonly TimeSpan MinBackoff = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(5);

    private int _isListening;

    public bool IsListening => Volatile.Read(ref _isListening) == 1;

    public static TimeSpan ComputeBackoffDelay(int attempt, double jitterSample)
    {
        var clampedAttempt = Math.Clamp(attempt, 0, 10);
        var baseMs = MinBackoff.TotalMilliseconds * Math.Pow(2, clampedAttempt);
        var cappedMs = Math.Min(baseMs, MaxBackoff.TotalMilliseconds);

        // Apply ±20% jitter centered at 1.0 using jitterSample in [0.0, 1.0].
        var sample = Math.Clamp(jitterSample, 0.0, 1.0);
        var multiplier = 0.8 + (sample * 0.4);
        var jitteredMs = Math.Clamp(cappedMs * multiplier, MinBackoff.TotalMilliseconds, MaxBackoff.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(jitteredMs);
    }

    public static string BuildListenerConnectionString(string rawConnectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(rawConnectionString)
        {
            Pooling = false,
            KeepAlive = 30
        };
        return builder.ConnectionString;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var rawConnectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(rawConnectionString))
        {
            logger.LogError("ConnectionStrings:DefaultConnection is missing; LISTEN/NOTIFY listener cannot start.");
            return;
        }

        var listenerConnectionString = BuildListenerConnectionString(rawConnectionString);
        var attempt = 0;
        var hasConnectedBefore = false;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = new NpgsqlConnection(listenerConnectionString);
                connection.Notification += (_, args) => HandleNotification(args.Channel, args.Payload);

                await connection.OpenAsync(stoppingToken).ConfigureAwait(false);

                await using (var cmd = new NpgsqlCommand(
                    $"LISTEN {EnvChangedChannel}; LISTEN {ApiKeyRevokedChannel};", connection))
                {
                    await cmd.ExecuteNonQueryAsync(stoppingToken).ConfigureAwait(false);
                }

                // Clear both caches immediately after (re)establishing LISTEN so no missed
                // notifications during startup or disconnect leave stale snapshots or revoked keys.
                snapshotCache.ClearAll();
                apiKeyCache.ClearAll();

                Volatile.Write(ref _isListening, 1);
                if (hasConnectedBefore)
                {
                    logger.LogInformation(
                        "Reconnected PostgreSQL LISTEN ({EnvChannel}, {KeyChannel}) and cleared SnapshotCache & ApiKeyCache.",
                        EnvChangedChannel,
                        ApiKeyRevokedChannel);
                }
                else
                {
                    logger.LogInformation(
                        "Listening on PostgreSQL channels {EnvChannel} and {KeyChannel}.",
                        EnvChangedChannel,
                        ApiKeyRevokedChannel);
                    hasConnectedBefore = true;
                }

                attempt = 0;

                while (!stoppingToken.IsCancellationRequested)
                {
                    await connection.WaitAsync(stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _isListening, 0);
                var delay = ComputeBackoffDelay(attempt, Random.Shared.NextDouble());
                attempt++;

                logger.LogWarning(
                    ex,
                    "PostgreSQL LISTEN connection dropped; retrying in {DelayMs}ms (attempt {Attempt}).",
                    (int)delay.TotalMilliseconds,
                    attempt);

                try
                {
                    await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
            finally
            {
                Volatile.Write(ref _isListening, 0);
            }
        }
    }

    internal void HandleNotification(string channel, string payload)
    {
        switch (channel)
        {
            case EnvChangedChannel:
                if (Guid.TryParse(payload, out var envId))
                {
                    snapshotCache.Evict(envId);
                    logger.LogDebug("Evicted snapshot cache for environment {EnvironmentId}.", envId);
                }
                else
                {
                    logger.LogWarning("Received invalid {Channel} payload: {Payload}.", channel, payload);
                }
                break;

            case ApiKeyRevokedChannel:
                if (!string.IsNullOrWhiteSpace(payload))
                {
                    apiKeyCache.Evict(payload);
                    logger.LogDebug("Evicted revoked API key hash from cache.");
                }
                else
                {
                    logger.LogWarning("Received empty {Channel} payload.", channel);
                }
                break;
        }
    }
}
