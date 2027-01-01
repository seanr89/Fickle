using Microsoft.Extensions.Primitives;

namespace FlagService.Api.Endpoints;

public static class ETagMatcher
{
    public static bool Matches(StringValues ifNoneMatchValues, string currentETag)
    {
        if (ifNoneMatchValues.Count == 0 || string.IsNullOrEmpty(currentETag))
        {
            return false;
        }

        var currentOpaque = StripWeakAndQuotes(currentETag.AsSpan());
        if (currentOpaque.IsEmpty)
        {
            return false;
        }

        foreach (var headerValue in ifNoneMatchValues)
        {
            if (string.IsNullOrWhiteSpace(headerValue))
            {
                continue;
            }

            if (MatchesHeaderValue(headerValue.AsSpan(), currentOpaque))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesHeaderValue(ReadOnlySpan<char> headerValue, ReadOnlySpan<char> currentOpaque)
    {
        var remaining = headerValue;
        while (!remaining.IsEmpty)
        {
            var commaIndex = IndexOfCommaOutsideQuotes(remaining);
            ReadOnlySpan<char> candidate;
            if (commaIndex < 0)
            {
                candidate = remaining;
                remaining = [];
            }
            else
            {
                candidate = remaining[..commaIndex];
                remaining = remaining[(commaIndex + 1)..];
            }

            candidate = candidate.Trim();
            if (candidate.IsEmpty)
            {
                continue;
            }

            if (candidate.Equals("*", StringComparison.Ordinal))
            {
                return true;
            }

            var candidateOpaque = StripWeakAndQuotes(candidate);
            if (!candidateOpaque.IsEmpty && candidateOpaque.Equals(currentOpaque, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static int IndexOfCommaOutsideQuotes(ReadOnlySpan<char> span)
    {
        var inQuotes = false;
        for (var i = 0; i < span.Length; i++)
        {
            var c = span[i];
            if (c == '"' && (i == 0 || span[i - 1] != '\\'))
            {
                inQuotes = !inQuotes;
            }
            else if (c == ',' && !inQuotes)
            {
                return i;
            }
        }

        return -1;
    }

    private static ReadOnlySpan<char> StripWeakAndQuotes(ReadOnlySpan<char> tag)
    {
        tag = tag.Trim();
        if (tag.StartsWith("W/", StringComparison.Ordinal))
        {
            tag = tag[2..];
        }

        if (tag.Length < 2 || tag[0] != '"' || tag[^1] != '"')
        {
            return [];
        }

        return tag[1..^1];
    }
}
