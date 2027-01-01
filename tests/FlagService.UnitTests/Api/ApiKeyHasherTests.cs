using FlagService.Api.Auth;

namespace FlagService.UnitTests.Api;

public sealed class ApiKeyHasherTests
{
    [Fact]
    public void Generate_ProducesValidFormatPrefixAndLowercaseSha256Hash()
    {
        var generated = ApiKeyHasher.Generate("prod");

        Assert.StartsWith("cfg_prod_", generated.RawKey, StringComparison.Ordinal);
        Assert.True(ApiKeyHasher.IsValidFormat(generated.RawKey));

        var token = generated.RawKey["cfg_prod_".Length..];
        Assert.Equal(43, token.Length); // 32 bytes base64url without padding
        Assert.Equal($"cfg_prod_{token[..4]}", generated.KeyPrefix);

        Assert.Equal(64, generated.KeyHash.Length);
        Assert.Equal(generated.KeyHash.ToLowerInvariant(), generated.KeyHash);
        Assert.Equal(ApiKeyHasher.ComputeHash(generated.RawKey), generated.KeyHash);
    }

    [Fact]
    public void Generate_ProducesUniqueKeys()
    {
        var a = ApiKeyHasher.Generate("staging");
        var b = ApiKeyHasher.Generate("staging");

        Assert.NotEqual(a.RawKey, b.RawKey);
        Assert.NotEqual(a.KeyHash, b.KeyHash);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("invalid")]
    [InlineData("pk_prod_abcdef")]
    [InlineData("cfg_Prod_abcdef")]
    [InlineData("cfg_prod_")]
    [InlineData("cfg_a_abcdef")]
    [InlineData("cfg_prod_has space")]
    [InlineData("cfg_prod_has$symbol")]
    public void IsValidFormat_RejectsInvalidKeys(string? rawKey)
    {
        Assert.False(ApiKeyHasher.IsValidFormat(rawKey));
    }

    [Fact]
    public void IsValidFormat_RejectsOversizedKey()
    {
        var key = "cfg_prod_" + new string('a', ApiKeyHasher.MaxKeyLength);
        Assert.False(ApiKeyHasher.IsValidFormat(key));
    }
}
