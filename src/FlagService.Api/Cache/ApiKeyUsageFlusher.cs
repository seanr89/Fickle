using System.Collections.Concurrent;
using FlagService.Api.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace FlagService.Api.Cache;

public sealed class ApiKeyUsageFlusher(
    IServiceScopeFactory scopeFactory,
    ILogger<ApiKeyUsageFlusher> logger,
    TimeSpan? flushInterval = null) : BackgroundService
{
    public static readonly TimeSpan DefaultFlushInterval = TimeSpan.FromMinutes(5);

    private readonly TimeSpan _flushInterval = flushInterval ?? DefaultFlushInterval;
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _pending = new();

    public int PendingCount => _pending.Count;

    public void Touch(Guid apiKeyId, DateTimeOffset usedAt)
    {
        var utc = usedAt.ToUniversalTime();
        _pending.AddOrUpdate(apiKeyId, utc, (_, existing) => utc > existing ? utc : existing);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_flushInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await FlushAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected on graceful shutdown.
        }
        finally
        {
            try
            {
                using var shutdownCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await FlushAsync(shutdownCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Final API key usage flush failed during shutdown.");
            }
        }
    }

    public async Task<int> FlushAsync(CancellationToken cancellationToken = default)
    {
        if (_pending.IsEmpty)
        {
            return 0;
        }

        var batch = new List<KeyValuePair<Guid, DateTimeOffset>>();
        foreach (var entry in _pending)
        {
            if (_pending.TryRemove(entry))
            {
                batch.Add(entry);
            }
        }

        if (batch.Count == 0)
        {
            return 0;
        }

        try
        {
            var ids = new Guid[batch.Count];
            var timestamps = new DateTimeOffset[batch.Count];
            for (var i = 0; i < batch.Count; i++)
            {
                ids[i] = batch[i].Key;
                timestamps[i] = batch[i].Value.ToUniversalTime();
            }

            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<ConfigDbContext>();

            var idsParam = new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
            {
                Value = ids
            };
            var timestampsParam = new NpgsqlParameter("timestamps", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz)
            {
                Value = timestamps
            };

            const string sql = """
                UPDATE api_keys AS k
                SET last_used_at = GREATEST(COALESCE(k.last_used_at, v.last_used_at), v.last_used_at)
                FROM unnest(@ids, @timestamps) AS v(id, last_used_at)
                WHERE k.id = v.id
                """;

            await dbContext.Database.ExecuteSqlRawAsync(sql, [idsParam, timestampsParam], cancellationToken)
                .ConfigureAwait(false);

            logger.LogDebug("Flushed last_used_at timestamps for {Count} API keys.", batch.Count);
            return batch.Count;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to flush {Count} API key usage timestamps; re-queuing.", batch.Count);
            foreach (var entry in batch)
            {
                Touch(entry.Key, entry.Value);
            }
            return 0;
        }
    }
}
