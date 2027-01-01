using FlagService.Api.Endpoints;
using Microsoft.Extensions.Primitives;

namespace FlagService.UnitTests.Api;

public sealed class ETagMatcherTests
{
    [Fact]
    public void Matches_ExactStrongETag_ReturnsTrue()
    {
        Assert.True(ETagMatcher.Matches("\"43\"", "\"43\""));
    }

    [Fact]
    public void Matches_WeakETag_ReturnsTrue()
    {
        Assert.True(ETagMatcher.Matches("W/\"43\"", "\"43\""));
        Assert.True(ETagMatcher.Matches("\"43\"", "W/\"43\""));
    }

    [Fact]
    public void Matches_CommaSeparatedList_ReturnsTrueWhenAnyMatches()
    {
        Assert.True(ETagMatcher.Matches("\"41\", \"42\", \"43\"", "\"43\""));
        Assert.True(ETagMatcher.Matches("\"41\", W/\"43\" , \"44\"", "\"43\""));
    }

    [Fact]
    public void Matches_MultipleHeaderValues_ReturnsTrueWhenAnyMatches()
    {
        var values = new StringValues(["\"40\"", "\"41\", W/\"43\""]);
        Assert.True(ETagMatcher.Matches(values, "\"43\""));
    }

    [Fact]
    public void Matches_Wildcard_ReturnsTrue()
    {
        Assert.True(ETagMatcher.Matches("*", "\"43\""));
        Assert.True(ETagMatcher.Matches(" * ", "\"43\""));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"42\"")]
    [InlineData("\"430\"")]
    [InlineData("\"4\"")]
    [InlineData("43")]
    [InlineData("w/\"43\"")]
    [InlineData("\"43")]
    public void Matches_NonMatchingOrMalformed_ReturnsFalse(string? ifNoneMatch)
    {
        var values = ifNoneMatch is null ? StringValues.Empty : new StringValues(ifNoneMatch);
        Assert.False(ETagMatcher.Matches(values, "\"43\""));
    }

    [Fact]
    public void Matches_EmptyCurrentETag_ReturnsFalse()
    {
        Assert.False(ETagMatcher.Matches("*", ""));
        Assert.False(ETagMatcher.Matches("\"43\"", ""));
    }
}
