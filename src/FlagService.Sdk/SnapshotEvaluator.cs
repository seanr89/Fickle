using System.Collections.Frozen;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace FlagService.Sdk;

internal static class SnapshotEvaluator
{
    internal static readonly JsonSerializerOptions DefaultJsonOptions = new(JsonSerializerDefaults.Web);

    internal static bool GetBool(
        FrozenDictionary<string, JsonElement> snapshot,
        string key,
        bool defaultValue,
        ILogger logger)
    {
        if (!snapshot.TryGetValue(key, out var element))
        {
            logger.LogDebug("Flag key '{Key}' not found in snapshot; returning default value.", key);
            return defaultValue;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            default:
                logger.LogWarning(
                    "Flag key '{Key}' has JSON kind {ValueKind}, expected Boolean; returning default value.",
                    key,
                    element.ValueKind);
                return defaultValue;
        }
    }

    internal static string GetString(
        FrozenDictionary<string, JsonElement> snapshot,
        string key,
        string defaultValue,
        ILogger logger)
    {
        if (!snapshot.TryGetValue(key, out var element))
        {
            logger.LogDebug("Flag key '{Key}' not found in snapshot; returning default value.", key);
            return defaultValue;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            return element.GetString() ?? defaultValue;
        }

        logger.LogWarning(
            "Flag key '{Key}' has JSON kind {ValueKind}, expected String; returning default value.",
            key,
            element.ValueKind);
        return defaultValue;
    }

    internal static int GetInt(
        FrozenDictionary<string, JsonElement> snapshot,
        string key,
        int defaultValue,
        ILogger logger)
    {
        if (!snapshot.TryGetValue(key, out var element))
        {
            logger.LogDebug("Flag key '{Key}' not found in snapshot; returning default value.", key);
            return defaultValue;
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var value))
        {
            return value;
        }

        logger.LogWarning(
            "Flag key '{Key}' has JSON kind {ValueKind} and cannot be read as Int32; returning default value.",
            key,
            element.ValueKind);
        return defaultValue;
    }

    internal static double GetDouble(
        FrozenDictionary<string, JsonElement> snapshot,
        string key,
        double defaultValue,
        ILogger logger)
    {
        if (!snapshot.TryGetValue(key, out var element))
        {
            logger.LogDebug("Flag key '{Key}' not found in snapshot; returning default value.", key);
            return defaultValue;
        }

        if (element.ValueKind == JsonValueKind.Number &&
            element.TryGetDouble(out var value) &&
            double.IsFinite(value))
        {
            return value;
        }

        logger.LogWarning(
            "Flag key '{Key}' has JSON kind {ValueKind} and cannot be read as a finite Double; returning default value.",
            key,
            element.ValueKind);
        return defaultValue;
    }

    internal static T GetJson<T>(
        FrozenDictionary<string, JsonElement> snapshot,
        string key,
        T defaultValue,
        ILogger logger)
    {
        if (!snapshot.TryGetValue(key, out var element))
        {
            logger.LogDebug("Flag key '{Key}' not found in snapshot; returning default value.", key);
            return defaultValue;
        }

        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            logger.LogWarning(
                "Flag key '{Key}' is {ValueKind}, expected JSON value for {TargetType}; returning default value.",
                key,
                element.ValueKind,
                typeof(T).Name);
            return defaultValue;
        }

        try
        {
            var deserialized = element.Deserialize<T>(DefaultJsonOptions);
            if (deserialized is null)
            {
                logger.LogWarning(
                    "Flag key '{Key}' deserialized to null for {TargetType}; returning default value.",
                    key,
                    typeof(T).Name);
                return defaultValue;
            }

            return deserialized;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            logger.LogWarning(
                ex,
                "Failed to deserialize flag key '{Key}' as {TargetType}; returning default value.",
                key,
                typeof(T).Name);
            return defaultValue;
        }
    }

    internal static async Task<FrozenDictionary<string, JsonElement>> ParseSnapshotPayloadAsync(
        Stream jsonStream,
        CancellationToken cancellationToken)
    {
        using var document = await JsonDocument.ParseAsync(jsonStream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Snapshot payload root must be a JSON object.");
        }

        if (!root.TryGetProperty("values", out var valuesElement) || valuesElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Snapshot payload must contain a JSON object 'values' property.");
        }

        return CloneObjectEntries(valuesElement);
    }

    internal static FrozenDictionary<string, JsonElement> CloneObjectEntries(JsonElement objectElement)
    {
        var entries = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in objectElement.EnumerateObject())
        {
            entries[property.Name] = property.Value.Clone();
        }

        return entries.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
