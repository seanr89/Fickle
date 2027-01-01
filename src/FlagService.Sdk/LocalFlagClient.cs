using System.Collections.Frozen;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlagService.Sdk;

/// <summary>
/// In-memory / file-backed <see cref="IFlagClient"/> implementation for local development
/// and unit tests that should not depend on a running FlagService server.
/// </summary>
public sealed class LocalFlagClient : IFlagClient
{
    private readonly FrozenDictionary<string, JsonElement> _snapshot;
    private readonly ILogger<LocalFlagClient> _logger;

    public LocalFlagClient(
        IReadOnlyDictionary<string, object?> values,
        ILogger<LocalFlagClient>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(values);

        _snapshot = BuildSnapshotFromDictionary(values);
        _logger = logger ?? NullLogger<LocalFlagClient>.Instance;
    }

    private LocalFlagClient(
        FrozenDictionary<string, JsonElement> snapshot,
        ILogger<LocalFlagClient>? logger)
    {
        _snapshot = snapshot;
        _logger = logger ?? NullLogger<LocalFlagClient>.Instance;
    }

    public static LocalFlagClient FromDictionary(
        IDictionary<string, object?> values,
        ILogger<LocalFlagClient>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(values);

        return new LocalFlagClient(BuildSnapshotFromDictionary(values), logger);
    }

    /// <summary>
    /// Loads flag values from a JSON file. Accepts either a flat JSON object of key/value pairs
    /// or a snapshot envelope containing a <c>values</c> object.
    /// </summary>
    public static LocalFlagClient FromJsonFile(string path, ILogger<LocalFlagClient>? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);

        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException($"Flag file '{path}' must contain a root JSON object.");
        }

        var source = root;
        if (root.TryGetProperty("values", out var valuesElement) &&
            valuesElement.ValueKind == JsonValueKind.Object &&
            (root.TryGetProperty("environment", out _) || root.TryGetProperty("revision", out _)))
        {
            source = valuesElement;
        }

        return new LocalFlagClient(SnapshotEvaluator.CloneObjectEntries(source), logger);
    }

    public bool GetBool(string key, bool defaultValue = false) =>
        SnapshotEvaluator.GetBool(_snapshot, key, defaultValue, _logger);

    public string GetString(string key, string defaultValue = "") =>
        SnapshotEvaluator.GetString(_snapshot, key, defaultValue, _logger);

    public int GetInt(string key, int defaultValue = 0) =>
        SnapshotEvaluator.GetInt(_snapshot, key, defaultValue, _logger);

    public double GetDouble(string key, double defaultValue = 0d) =>
        SnapshotEvaluator.GetDouble(_snapshot, key, defaultValue, _logger);

    public T GetJson<T>(string key, T defaultValue) =>
        SnapshotEvaluator.GetJson(_snapshot, key, defaultValue, _logger);

    private static FrozenDictionary<string, JsonElement> BuildSnapshotFromDictionary(
        IEnumerable<KeyValuePair<string, object?>> values)
    {
        var entries = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            if (value is JsonElement element)
            {
                entries[key] = element.Clone();
            }
            else
            {
                entries[key] = JsonSerializer.SerializeToElement(value, SnapshotEvaluator.DefaultJsonOptions).Clone();
            }
        }

        return entries.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
