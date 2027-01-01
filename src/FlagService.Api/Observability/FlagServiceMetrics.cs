using System.Diagnostics.Metrics;

namespace FlagService.Api.Observability;

public sealed class FlagServiceMetrics : IDisposable
{
    public const string MeterName = "FlagService.Api";
    public const string MeterVersion = "1.0.0";

    private readonly Meter _meter;
    private readonly Counter<long> _sdkSnapshotRequests;
    private readonly Counter<long> _snapshotCacheHits;
    private readonly Counter<long> _snapshotCacheMisses;
    private readonly Counter<long> _adminMutations;
    private readonly Histogram<double> _snapshotBuildDurationMs;

    public FlagServiceMetrics(IMeterFactory meterFactory)
    {
        _meter = meterFactory.Create(MeterName, MeterVersion);
        _sdkSnapshotRequests = _meter.CreateCounter<long>(
            "sdk_snapshot_requests_total",
            unit: "{request}",
            description: "Total number of SDK snapshot requests partitioned by status code and environment.");
        _snapshotCacheHits = _meter.CreateCounter<long>(
            "snapshot_cache_hits_total",
            unit: "{hit}",
            description: "Total number of in-memory SnapshotCache hits.");
        _snapshotCacheMisses = _meter.CreateCounter<long>(
            "snapshot_cache_misses_total",
            unit: "{miss}",
            description: "Total number of in-memory SnapshotCache misses.");
        _adminMutations = _meter.CreateCounter<long>(
            "admin_mutations_total",
            unit: "{mutation}",
            description: "Total number of control plane mutations partitioned by action and environment.");
        _snapshotBuildDurationMs = _meter.CreateHistogram<double>(
            "snapshot_build_duration_ms",
            unit: "ms",
            description: "Duration to build and serialize an environment snapshot from PostgreSQL.");
    }

    public void RecordSnapshotRequest(int statusCode, string environmentSlug)
    {
        _sdkSnapshotRequests.Add(
            1,
            new KeyValuePair<string, object?>("status", statusCode.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new KeyValuePair<string, object?>("env", environmentSlug));
    }

    public void RecordCacheHit(string environmentSlug)
    {
        _snapshotCacheHits.Add(1, new KeyValuePair<string, object?>("env", environmentSlug));
    }

    public void RecordCacheMiss(string environmentSlug)
    {
        _snapshotCacheMisses.Add(1, new KeyValuePair<string, object?>("env", environmentSlug));
    }

    public void RecordAdminMutation(string action, string environmentSlug)
    {
        _adminMutations.Add(
            1,
            new KeyValuePair<string, object?>("action", action),
            new KeyValuePair<string, object?>("env", environmentSlug));
    }

    public void RecordSnapshotBuildDuration(string environmentSlug, double durationMs)
    {
        _snapshotBuildDurationMs.Record(durationMs, new KeyValuePair<string, object?>("env", environmentSlug));
    }

    public void Dispose() => _meter.Dispose();
}
