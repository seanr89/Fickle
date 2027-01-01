using System.Text;
using FlagService.Api.Domain;

namespace FlagService.UnitTests;

public sealed class KeyValidatorTests
{
    [Theory]
    [InlineData("abc")]
    [InlineData("a1b")]
    [InlineData("checkout.apple_pay_enabled")]
    [InlineData("billing-retry.limit_2")]
    [InlineData("0abc-123.xyz_9")]
    public void IsValidEntryKey_AcceptsValidKeys(string key)
    {
        Assert.True(KeyValidator.IsValidEntryKey(key));
    }

    [Fact]
    public void IsValidEntryKey_AcceptsMaxLength100()
    {
        var key = "a" + new string('b', 99);
        Assert.Equal(100, key.Length);
        Assert.True(KeyValidator.IsValidEntryKey(key));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("Upper.case")]
    [InlineData("has space")]
    [InlineData(".leading_dot")]
    [InlineData("-leading_dash")]
    [InlineData("_leading_underscore")]
    [InlineData("invalid/slash")]
    [InlineData("invalid$char")]
    [InlineData("trailing\n")]
    public void IsValidEntryKey_RejectsInvalidKeys(string? key)
    {
        Assert.False(KeyValidator.IsValidEntryKey(key));
    }

    [Fact]
    public void IsValidEntryKey_RejectsLength101()
    {
        var key = "a" + new string('b', 100);
        Assert.Equal(101, key.Length);
        Assert.False(KeyValidator.IsValidEntryKey(key));
    }

    [Theory]
    [InlineData("de")]
    [InlineData("dev")]
    [InlineData("staging")]
    [InlineData("prod-us-1")]
    [InlineData("01")]
    public void IsValidEnvironmentSlug_AcceptsValidSlugs(string slug)
    {
        Assert.True(KeyValidator.IsValidEnvironmentSlug(slug));
    }

    [Fact]
    public void IsValidEnvironmentSlug_AcceptsMaxLength32()
    {
        var slug = "a" + new string('1', 31);
        Assert.Equal(32, slug.Length);
        Assert.True(KeyValidator.IsValidEnvironmentSlug(slug));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("Dev")]
    [InlineData("dev_1")]
    [InlineData("dev.1")]
    [InlineData("-dev")]
    [InlineData("dev env")]
    [InlineData("dev\n")]
    public void IsValidEnvironmentSlug_RejectsInvalidSlugs(string? slug)
    {
        Assert.False(KeyValidator.IsValidEnvironmentSlug(slug));
    }

    [Fact]
    public void IsValidEnvironmentSlug_RejectsLength33()
    {
        var slug = "a" + new string('1', 32);
        Assert.Equal(33, slug.Length);
        Assert.False(KeyValidator.IsValidEnvironmentSlug(slug));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   \t\n  ", false)]
    [InlineData("Rollback incident #42", true)]
    [InlineData("  ok  ", true)]
    public void IsValidReason_ChecksTrimmedNonEmpty(string? reason, bool expected)
    {
        Assert.Equal(expected, KeyValidator.IsValidReason(reason));
    }

    [Fact]
    public void IsWithinMaxJsonSize_String_ChecksUtf8ByteCount()
    {
        Assert.False(KeyValidator.IsWithinMaxJsonSize((string?)null));
        Assert.True(KeyValidator.IsWithinMaxJsonSize(new string('a', KeyValidator.MaxJsonValueBytes)));
        Assert.False(KeyValidator.IsWithinMaxJsonSize(new string('a', KeyValidator.MaxJsonValueBytes + 1)));

        // Multi-byte UTF-8 character ('é' is 2 bytes in UTF-8)
        var halfLengthMultiByte = new string('é', KeyValidator.MaxJsonValueBytes / 2);
        Assert.Equal(KeyValidator.MaxJsonValueBytes, Encoding.UTF8.GetByteCount(halfLengthMultiByte));
        Assert.True(KeyValidator.IsWithinMaxJsonSize(halfLengthMultiByte));
        Assert.False(KeyValidator.IsWithinMaxJsonSize(halfLengthMultiByte + "a"));
    }

    [Fact]
    public void IsWithinMaxJsonSize_Span_ChecksExactBoundary()
    {
        Assert.True(KeyValidator.IsWithinMaxJsonSize(new byte[KeyValidator.MaxJsonValueBytes]));
        Assert.False(KeyValidator.IsWithinMaxJsonSize(new byte[KeyValidator.MaxJsonValueBytes + 1]));
    }
}
