using System.Text;
using System.Text.RegularExpressions;

namespace FlagService.Api.Domain;

public static partial class KeyValidator
{
    public const int MaxJsonValueBytes = 64 * 1024; // 64 KB UTF-8

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9._-]{2,99}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex EntryKeyRegex();

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{1,31}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex EnvironmentSlugRegex();

    public static bool IsValidEntryKey(string? key) =>
        !string.IsNullOrEmpty(key) && EntryKeyRegex().IsMatch(key);

    public static bool IsValidEnvironmentSlug(string? slug) =>
        !string.IsNullOrEmpty(slug) && EnvironmentSlugRegex().IsMatch(slug);

    public static bool IsValidReason(string? reason) =>
        !string.IsNullOrWhiteSpace(reason);

    public static bool IsWithinMaxJsonSize(string? json) =>
        json is not null && Encoding.UTF8.GetByteCount(json) <= MaxJsonValueBytes;

    public static bool IsWithinMaxJsonSize(ReadOnlySpan<byte> utf8Json) =>
        utf8Json.Length <= MaxJsonValueBytes;
}
