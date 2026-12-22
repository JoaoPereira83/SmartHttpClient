using System.Net.Http.Headers;

namespace SmartHttpClient.Internal;

/// <summary>
/// Reads Retry-After and the common rate-limit headers (IETF RateLimit-*, X-RateLimit-*, OpenAI and Anthropic).
/// </summary>
internal static class RateLimits
{
    private static readonly string[] _remainingHeaders =
    [
        "RateLimit-Remaining",
        "X-RateLimit-Remaining",
        "x-ratelimit-remaining-requests",
        "anthropic-ratelimit-requests-remaining"
    ];

    private static readonly string[] _limitHeaders =
    [
        "RateLimit-Limit",
        "X-RateLimit-Limit",
        "x-ratelimit-limit-requests",
        "anthropic-ratelimit-requests-limit"
    ];

    /// <summary>
    /// Gets how long the server asked the client to wait, from the Retry-After header.
    /// </summary>
    internal static TimeSpan? RetryAfter(HttpResponseMessage response)
        => RetryAfter(response.Headers.RetryAfter);

    internal static TimeSpan? RetryAfter(RetryConditionHeaderValue? retryAfter)
    {
        if (retryAfter?.Delta is { } delta)
        {
            return delta;
        }

        if (retryAfter?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    internal static long? Remaining(HttpResponseMessage response) => FirstNumber(response.Headers, _remainingHeaders);

    internal static long? Limit(HttpResponseMessage response) => FirstNumber(response.Headers, _limitHeaders);

    private static long? FirstNumber(HttpResponseHeaders headers, string[] names)
    {
        foreach (var name in names)
        {
            if (headers.TryGetValues(name, out var values) && LeadingNumber(values.FirstOrDefault()) is { } number)
            {
                return number;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads the number at the start of a value such as "100" or "100, 100;w=60".
    /// </summary>
    private static long? LeadingNumber(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var span = value.AsSpan().Trim();
        var length = 0;

        while (length < span.Length && char.IsAsciiDigit(span[length]))
        {
            length++;
        }

        return length > 0 && long.TryParse(span[..length], out var number) ? number : null;
    }
}
