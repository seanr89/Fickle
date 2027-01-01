using System.Text;
using System.Text.Json;
using FlagService.Api.Domain;

namespace FlagService.UnitTests;

public sealed class ValueTypeValidatorTests
{
    [Theory]
    [InlineData("true", "true")]
    [InlineData(" false ", "false")]
    public void Validate_Boolean_AcceptsJsonBooleans(string raw, string expectedCanonical)
    {
        var result = ValueTypeValidator.Validate(ConfigValueType.Boolean, raw);
        Assert.True(result.IsValid);
        Assert.Equal(expectedCanonical, result.CanonicalJson);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData("\"true\"")]
    [InlineData("\"false\"")]
    [InlineData("1")]
    [InlineData("0")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void Validate_Boolean_RejectsNonBooleansAndStringifiedBooleans(string raw)
    {
        var result = ValueTypeValidator.Validate(ConfigValueType.Boolean, raw);
        Assert.False(result.IsValid);
        Assert.Null(result.CanonicalJson);
        Assert.NotNull(result.Error);
    }

    [Theory]
    [InlineData("\"\"", "\"\"")]
    [InlineData(" \"hello world\" ", "\"hello world\"")]
    [InlineData("\"line1\\nline2\"", "\"line1\\nline2\"")]
    public void Validate_String_AcceptsJsonStrings(string raw, string expectedCanonical)
    {
        var result = ValueTypeValidator.Validate(ConfigValueType.String, raw);
        Assert.True(result.IsValid);
        Assert.Equal(expectedCanonical, result.CanonicalJson);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void Validate_String_RejectsNonStrings(string raw)
    {
        var result = ValueTypeValidator.Validate(ConfigValueType.String, raw);
        Assert.False(result.IsValid);
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData(" -42 ", "-42")]
    [InlineData("3.14159", "3.14159")]
    [InlineData("1e5", "1e5")]
    [InlineData("9007199254740993", "9007199254740993")]
    public void Validate_Number_AcceptsFiniteJsonNumbers(string raw, string expectedCanonical)
    {
        var result = ValueTypeValidator.Validate(ConfigValueType.Number, raw);
        Assert.True(result.IsValid);
        Assert.Equal(expectedCanonical, result.CanonicalJson);
    }

    [Theory]
    [InlineData("\"42\"")]
    [InlineData("\"3.14\"")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("1e309")]
    [InlineData("-1e309")]
    public void Validate_Number_RejectsStringifiedNonNumbersAndNonFinite(string raw)
    {
        var result = ValueTypeValidator.Validate(ConfigValueType.Number, raw);
        Assert.False(result.IsValid);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void Validate_Json_AcceptsAndCompactsObjectsAndArrays()
    {
        var objResult = ValueTypeValidator.Validate(
            ConfigValueType.Json,
            "{\n  \"retries\": 3,\n  \"endpoints\": [ \"a\", \"b\" ],\n  \"enabled\": true,\n  \"note\": null\n}");
        Assert.True(objResult.IsValid);
        Assert.Equal("{\"retries\":3,\"endpoints\":[\"a\",\"b\"],\"enabled\":true,\"note\":null}", objResult.CanonicalJson);

        var arrResult = ValueTypeValidator.Validate(ConfigValueType.Json, "[ 1, 2, { \"k\": \"v\" } ]");
        Assert.True(arrResult.IsValid);
        Assert.Equal("[1,2,{\"k\":\"v\"}]", arrResult.CanonicalJson);
    }

    [Theory]
    [InlineData("\"string\"")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("{\"bad\":1e500}")]
    [InlineData("[1,2,1e500]")]
    public void Validate_Json_RejectsPrimitivesAndNonFiniteNestedNumbers(string raw)
    {
        var result = ValueTypeValidator.Validate(ConfigValueType.Json, raw);
        Assert.False(result.IsValid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{invalid")]
    [InlineData("{\"a\":1,}")]
    [InlineData("{/*comment*/\"a\":1}")]
    public void Validate_RejectsEmptyMalformedCommentsAndTrailingCommas(string? raw)
    {
        var result = ValueTypeValidator.Validate(ConfigValueType.Json, raw);
        Assert.False(result.IsValid);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void Validate_RejectsPayloadsExceeding64Kb()
    {
        var oversized = "\"" + new string('x', KeyValidator.MaxJsonValueBytes) + "\"";
        Assert.True(Encoding.UTF8.GetByteCount(oversized) > KeyValidator.MaxJsonValueBytes);

        var strResult = ValueTypeValidator.Validate(ConfigValueType.String, oversized);
        Assert.False(strResult.IsValid);
        Assert.Contains("65536", strResult.Error);

        var utf8Result = ValueTypeValidator.ValidateUtf8(ConfigValueType.String, Encoding.UTF8.GetBytes(oversized));
        Assert.False(utf8Result.IsValid);

        using var doc = JsonDocument.Parse(oversized);
        var elemResult = ValueTypeValidator.Validate(ConfigValueType.String, doc.RootElement);
        Assert.False(elemResult.IsValid);
    }

    [Fact]
    public void ValidateUtf8_RejectsEmpty()
    {
        var result = ValueTypeValidator.ValidateUtf8(ConfigValueType.Boolean, ReadOnlyMemory<byte>.Empty);
        Assert.False(result.IsValid);
    }

    [Fact]
    public void Validate_JsonElement_HandlesValidAndUndefined()
    {
        var undefinedResult = ValueTypeValidator.Validate(ConfigValueType.Boolean, default(JsonElement));
        Assert.False(undefinedResult.IsValid);

        using var doc = JsonDocument.Parse("{\"flag\":true}");
        var validResult = ValueTypeValidator.Validate(ConfigValueType.Json, doc.RootElement);
        Assert.True(validResult.IsValid);
        Assert.Equal("{\"flag\":true}", validResult.CanonicalJson);
    }

    [Fact]
    public void Validate_UnsupportedEnumValue_ReturnsFailure()
    {
        var result = ValueTypeValidator.Validate((ConfigValueType)999, "true");
        Assert.False(result.IsValid);
        Assert.Contains("Unsupported", result.Error);
    }
}
