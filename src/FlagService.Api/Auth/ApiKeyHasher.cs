using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FlagService.Api.Auth;

public sealed record GeneratedApiKey(string RawKey, string KeyPrefix, string KeyHash);

public static partial class ApiKeyHasher
{
    public const int EntropyBytes = 32;
    public const int PrefixTokenLength = 4;
    public const int MaxKeyLength = 256;

    [GeneratedRegex(@"\Acfg_[a-z0-9][a-z0-9-]{1,31}_[A-Za-z0-9_-]+\z", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex ApiKeyFormatRegex();

    public static bool IsValidFormat(string? rawKey) =>
        !string.IsNullOrEmpty(rawKey) &&
        rawKey.Length <= MaxKeyLength &&
        ApiKeyFormatRegex().IsMatch(rawKey);

    public static string ComputeHash(string rawKey)
    {
        var utf8 = Encoding.UTF8.GetBytes(rawKey);
        var digest = SHA256.HashData(utf8);
        return Convert.ToHexStringLower(digest);
    }

    public static GeneratedApiKey Generate(string environmentSlug)
    {
        var randomBytes = RandomNumberGenerator.GetBytes(EntropyBytes);
        var token = Convert.ToBase64String(randomBytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        var rawKey = $"cfg_{environmentSlug}_{token}";
        var keyPrefix = $"cfg_{environmentSlug}_{token[..PrefixTokenLength]}";
        var keyHash = ComputeHash(rawKey);

        return new GeneratedApiKey(rawKey, keyPrefix, keyHash);
    }
}
