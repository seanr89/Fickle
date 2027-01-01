using System.Buffers;
using System.Text;
using System.Text.Json;

namespace FlagService.Api.Domain;

public sealed record ValueValidationResult(bool IsValid, string? CanonicalJson, string? Error)
{
    public static ValueValidationResult Success(string canonicalJson) =>
        new(true, canonicalJson, null);

    public static ValueValidationResult Failure(string error) =>
        new(false, null, error);
}

public static class ValueTypeValidator
{
    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow
    };

    public static ValueValidationResult Validate(ConfigValueType valueType, string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return ValueValidationResult.Failure("Value must be a non-empty JSON literal.");
        }

        var byteCount = Encoding.UTF8.GetByteCount(rawJson);
        if (byteCount > KeyValidator.MaxJsonValueBytes)
        {
            return ValueValidationResult.Failure(
                $"Value exceeds maximum allowed UTF-8 size of {KeyValidator.MaxJsonValueBytes} bytes.");
        }

        var utf8Bytes = Encoding.UTF8.GetBytes(rawJson);
        return ValidateUtf8(valueType, utf8Bytes);
    }

    public static ValueValidationResult Validate(ConfigValueType valueType, JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Undefined)
        {
            return ValueValidationResult.Failure("Value must be a valid JSON literal.");
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            element.WriteTo(writer);
        }

        if (!KeyValidator.IsWithinMaxJsonSize(buffer.WrittenSpan))
        {
            return ValueValidationResult.Failure(
                $"Value exceeds maximum allowed UTF-8 size of {KeyValidator.MaxJsonValueBytes} bytes.");
        }

        return ValidateElement(valueType, element, buffer.WrittenSpan);
    }

    public static ValueValidationResult ValidateUtf8(ConfigValueType valueType, ReadOnlyMemory<byte> utf8Json)
    {
        if (utf8Json.IsEmpty)
        {
            return ValueValidationResult.Failure("Value must be a non-empty JSON literal.");
        }

        if (!KeyValidator.IsWithinMaxJsonSize(utf8Json.Span))
        {
            return ValueValidationResult.Failure(
                $"Value exceeds maximum allowed UTF-8 size of {KeyValidator.MaxJsonValueBytes} bytes.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8Json, ParseOptions);
        }
        catch (JsonException ex)
        {
            return ValueValidationResult.Failure($"Malformed JSON payload: {ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
            {
                root.WriteTo(writer);
            }

            if (!KeyValidator.IsWithinMaxJsonSize(buffer.WrittenSpan))
            {
                return ValueValidationResult.Failure(
                    $"Canonical JSON value exceeds maximum allowed UTF-8 size of {KeyValidator.MaxJsonValueBytes} bytes.");
            }

            return ValidateElement(valueType, root, buffer.WrittenSpan);
        }
    }

    private static ValueValidationResult ValidateElement(
        ConfigValueType valueType,
        JsonElement element,
        ReadOnlySpan<byte> canonicalUtf8)
    {
        switch (valueType)
        {
            case ConfigValueType.Boolean:
                if (element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return ValueValidationResult.Failure(
                        $"Expected a JSON boolean (true or false), but received {element.ValueKind}.");
                }
                break;

            case ConfigValueType.String:
                if (element.ValueKind != JsonValueKind.String)
                {
                    return ValueValidationResult.Failure(
                        $"Expected a JSON string, but received {element.ValueKind}.");
                }
                break;

            case ConfigValueType.Number:
                if (element.ValueKind != JsonValueKind.Number)
                {
                    return ValueValidationResult.Failure(
                        $"Expected a JSON number, but received {element.ValueKind}.");
                }

                if (!IsFiniteNumber(element))
                {
                    return ValueValidationResult.Failure("JSON number must be finite.");
                }
                break;

            case ConfigValueType.Json:
                if (element.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
                {
                    return ValueValidationResult.Failure(
                        $"Expected a JSON object or array, but received {element.ValueKind}.");
                }

                if (!AllNestedNumbersAreFinite(element))
                {
                    return ValueValidationResult.Failure("JSON payload contains a non-finite number.");
                }
                break;

            default:
                return ValueValidationResult.Failure($"Unsupported value type '{valueType}'.");
        }

        return ValueValidationResult.Success(Encoding.UTF8.GetString(canonicalUtf8));
    }

    private static bool IsFiniteNumber(JsonElement element) =>
        element.TryGetDouble(out var number) && double.IsFinite(number);

    private static bool AllNestedNumbersAreFinite(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                return IsFiniteNumber(element);

            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (!AllNestedNumbersAreFinite(property.Value))
                    {
                        return false;
                    }
                }
                return true;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (!AllNestedNumbersAreFinite(item))
                    {
                        return false;
                    }
                }
                return true;

            default:
                return true;
        }
    }
}
