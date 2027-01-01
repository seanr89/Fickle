using System.Collections.Frozen;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FlagService.Sdk;

/// <summary>
/// Thread-safe FlagService client that polls <c>GET /api/sdk/snapshot</c> with <c>ETag</c> /
/// <c>If-None-Match</c> conditional requests and swaps an immutable snapshot atomically.
/// </summary>
public sealed class FlagClient : IFlagClient, IHostedService, IDisposable, IAsyncDisposable
{
    private const string ApiKeyHeaderName = "X-Api-Key";
    private const string IfNoneMatchHeaderName = "If-None-Match";
    private const string ETagHeaderName = "ETag";

    private readonly HttpClient _httpClient;
    private readonly FlagClientOptions _options;
    private readonly ILogger<FlagClient> _logger;
    private readonly Func<double> _randomDouble;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly Uri _snapshotUri;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private FrozenDictionary<string, JsonElement> _snapshot = FrozenDictionary<string, JsonElement>.Empty;
    private string? _etag;
    private CancellationTokenSource? _pollingCts;
    private Task? _pollingTask;
    private int _disposed;

    public FlagClient(
        HttpClient httpClient,
        IOptions<FlagClientOptions> options,
        ILogger<FlagClient>? logger = null)
        : this(
            httpClient,
            (options ?? throw new ArgumentNullException(nameof(options))).Value,
            logger,
            randomDouble: null,
            delayAsync: null)
    {
    }

    internal FlagClient(
        HttpClient httpClient,
        FlagClientOptions options,
        ILogger<FlagClient>? logger = null,
        Func<double>? randomDouble = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);

        options.Validate();

        _httpClient = httpClient;
        _options = options;
        _logger = logger ?? NullLogger<FlagClient>.Instance;
        _randomDouble = randomDouble ?? (() => Random.Shared.NextDouble());
        _delayAsync = delayAsync ?? Task.Delay;
        _snapshotUri = options.BuildSnapshotUri();
    }

    internal FrozenDictionary<string, JsonElement> CurrentSnapshot => Volatile.Read(ref _snapshot);

    internal string? CurrentETag => Volatile.Read(ref _etag);

    public bool GetBool(string key, bool defaultValue = false) =>
        SnapshotEvaluator.GetBool(Volatile.Read(ref _snapshot), key, defaultValue, _logger);

    public string GetString(string key, string defaultValue = "") =>
        SnapshotEvaluator.GetString(Volatile.Read(ref _snapshot), key, defaultValue, _logger);

    public int GetInt(string key, int defaultValue = 0) =>
        SnapshotEvaluator.GetInt(Volatile.Read(ref _snapshot), key, defaultValue, _logger);

    public double GetDouble(string key, double defaultValue = 0d) =>
        SnapshotEvaluator.GetDouble(Volatile.Read(ref _snapshot), key, defaultValue, _logger);

    public T GetJson<T>(string key, T defaultValue) =>
        SnapshotEvaluator.GetJson(Volatile.Read(ref _snapshot), key, defaultValue, _logger);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_pollingTask is not null)
            {
                return;
            }

            await PerformInitialFetchAsync(cancellationToken).ConfigureAwait(false);

            var cts = new CancellationTokenSource();
            _pollingCts = cts;
            _pollingTask = RunPollingLoopAsync(cts.Token);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        CancellationTokenSource? cts;
        Task? pollingTask;

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cts = _pollingCts;
            pollingTask = _pollingTask;
            _pollingCts = null;
            _pollingTask = null;
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (cts is null)
        {
            return;
        }

        try
        {
            await cts.CancelAsync().ConfigureAwait(false);
            if (pollingTask is not null)
            {
                await pollingTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Expected when polling loop stops due to cts cancellation.
        }
        finally
        {
            cts.Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        CancellationTokenSource? cts;
        Task? pollingTask;

        _lifecycleLock.Wait();
        try
        {
            cts = _pollingCts;
            pollingTask = _pollingTask;
            _pollingCts = null;
            _pollingTask = null;
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
                pollingTask?.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                // Expected during shutdown.
            }
            finally
            {
                cts.Dispose();
            }
        }

        _lifecycleLock.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        CancellationTokenSource? cts;
        Task? pollingTask;

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            cts = _pollingCts;
            pollingTask = _pollingTask;
            _pollingCts = null;
            _pollingTask = null;
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (cts is not null)
        {
            try
            {
                await cts.CancelAsync().ConfigureAwait(false);
                if (pollingTask is not null)
                {
                    await pollingTask.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Expected during shutdown.
            }
            finally
            {
                cts.Dispose();
            }
        }

        _lifecycleLock.Dispose();
    }

    internal TimeSpan ComputeNextPollDelay()
    {
        var baseMs = _options.PollInterval.TotalMilliseconds;
        var jitter = _options.JitterFraction;
        if (jitter <= 0d)
        {
            return _options.PollInterval;
        }

        var sample = Math.Clamp(_randomDouble(), 0d, 1d);
        var multiplier = 1d + (((sample * 2d) - 1d) * jitter);
        return TimeSpan.FromMilliseconds(baseMs * multiplier);
    }

    internal Task PollOnceAsync(CancellationToken cancellationToken) =>
        FetchSnapshotAsync(isStartup: false, cancellationToken);

    private async Task PerformInitialFetchAsync(CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_options.StartupTimeout);

        try
        {
            await FetchSnapshotAsync(isStartup: true, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            if (_options.FailOpenOnStartup)
            {
                _logger.LogWarning(
                    ex,
                    "Initial FlagService snapshot fetch timed out after {StartupTimeout}; starting fail-open with empty snapshot.",
                    _options.StartupTimeout);
                return;
            }

            throw new TimeoutException(
                $"Initial FlagService snapshot fetch timed out after {_options.StartupTimeout}.",
                ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException)
        {
            if (_options.FailOpenOnStartup)
            {
                _logger.LogWarning(
                    ex,
                    "Initial FlagService snapshot fetch failed; starting fail-open with empty snapshot.");
                return;
            }

            throw;
        }
    }

    private async Task RunPollingLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var delay = ComputeNextPollDelay();
                await _delayAsync(delay, cancellationToken).ConfigureAwait(false);
                await FetchSnapshotAsync(isStartup: false, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Background FlagService snapshot poll failed; retaining last-known-good snapshot.");
            }
        }
    }

    private async Task FetchSnapshotAsync(bool isStartup, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _snapshotUri);
        request.Headers.TryAddWithoutValidation(ApiKeyHeaderName, _options.ApiKey);

        if (!isStartup)
        {
            var currentETag = Volatile.Read(ref _etag);
            if (!string.IsNullOrWhiteSpace(currentETag))
            {
                request.Headers.TryAddWithoutValidation(IfNoneMatchHeaderName, currentETag);
            }
        }

        using var response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotModified && !isStartup)
        {
            _logger.LogDebug("FlagService snapshot unchanged (304 Not Modified).");
            return;
        }

        if (response.StatusCode != HttpStatusCode.OK)
        {
            var message = $"FlagService snapshot request returned unexpected status {(int)response.StatusCode} ({response.StatusCode}).";
            if (isStartup)
            {
                throw new HttpRequestException(message, inner: null, response.StatusCode);
            }

            _logger.LogWarning(
                "FlagService snapshot poll returned status {StatusCode}; retaining last-known-good snapshot.",
                (int)response.StatusCode);
            return;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var nextSnapshot = await SnapshotEvaluator.ParseSnapshotPayloadAsync(stream, cancellationToken)
            .ConfigureAwait(false);

        var nextETag = ExtractETag(response);

        Volatile.Write(ref _snapshot, nextSnapshot);
        Volatile.Write(ref _etag, nextETag);

        _logger.LogDebug(
            "Updated FlagService snapshot with {Count} entries (ETag={ETag}).",
            nextSnapshot.Count,
            nextETag);
    }

    private static string? ExtractETag(HttpResponseMessage response)
    {
        if (response.Headers.ETag is not null)
        {
            return response.Headers.ETag.ToString();
        }

        if (response.Headers.TryGetValues(ETagHeaderName, out var values))
        {
            foreach (var value in values)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }
        }

        return null;
    }
}
