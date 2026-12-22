using SmartHttpClient.Internal;
using SmartHttpClient.Utility;

using System.Net;
using System.Text.Json;

namespace SmartHttpClient.Models;

/// <summary>
/// The full outcome of an HTTP call, similar to Postman's response panel: status, headers, raw body,
/// timing and, when possible, the body deserialized as <typeparamref name="T"/>.
/// Returned by <see cref="IHTTPClientWrapper.SendForResultAsync{T}(HTTPClientRequest)"/>, which does not throw
/// for non-success status codes or for bodies that cannot be deserialized.
/// </summary>
/// <typeparam name="T">The type the response body is deserialized to.</typeparam>
public class HttpResult<T>
{
    /// <summary>
    /// Gets the HTTP status code returned by the server.
    /// </summary>
    public HttpStatusCode StatusCode { get; init; }

    /// <summary>
    /// Gets the reason phrase returned by the server, e.g. "Unprocessable Entity".
    /// </summary>
    public string? ReasonPhrase { get; init; }

    /// <summary>
    /// Gets a value indicating whether the status code was in the 2xx range.
    /// </summary>
    public bool IsSuccessStatusCode { get; init; }

    /// <summary>
    /// Gets a value indicating whether the call succeeded: a 2xx status code and a body that could be
    /// read as <typeparamref name="T"/> (or no body at all).
    /// </summary>
    public bool IsSuccess => IsSuccessStatusCode && DeserializationError is null;

    /// <summary>
    /// Gets the deserialized body. Null when the status code was not 2xx, when the body was empty,
    /// or when the body could not be read as <typeparamref name="T"/> (see <see cref="DeserializationError"/>).
    /// </summary>
    public T? Data { get; init; }

    /// <summary>
    /// Gets the raw response body as text, exactly as the server sent it. Null for file downloads.
    /// </summary>
    public string? RawContent
    {
        get => _rawContent ?? Body?.Text;
        init => _rawContent = value;
    }

    private readonly string? _rawContent;

    /// <summary>
    /// The body as received. <see cref="RawContent"/> is only decoded from it when read, so successful JSON
    /// responses are never copied into a string unless you ask for the text.
    /// </summary>
    internal ResponseBody? Body { get; init; }

    /// <summary>
    /// Gets how long the server asked you to wait before trying again (the Retry-After header), usually sent with
    /// 429 Too Many Requests or 503 Service Unavailable. Null when the server did not say.
    /// </summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>
    /// Gets how many requests you have left in the current window, from the rate-limit headers that most APIs send
    /// (RateLimit-Remaining, X-RateLimit-Remaining, and the OpenAI and Anthropic request headers). Null when not sent.
    /// </summary>
    public long? RateLimitRemaining { get; init; }

    /// <summary>
    /// Gets how many requests are allowed in the current window, from the same headers as
    /// <see cref="RateLimitRemaining"/>. Null when not sent.
    /// </summary>
    public long? RateLimitLimit { get; init; }

    /// <summary>
    /// Gets the media type of the response, e.g. "application/json". Null if the server did not send one.
    /// </summary>
    public string? ContentType { get; init; }

    /// <summary>
    /// Gets the size of the response body in bytes, like Postman's "Size" (body only, not headers).
    /// </summary>
    public long? ContentLength { get; init; }

    /// <summary>
    /// Gets the response and content headers, keyed case-insensitively.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Headers { get; init; }
        = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets the HTTP method that was sent.
    /// </summary>
    public HttpMethod? RequestMethod { get; init; }

    /// <summary>
    /// Gets the exact URL that was sent, including the query string built from
    /// <see cref="HTTPClientRequest.EndpointParams"/>. Useful for checking what the server actually received.
    /// An API key sent in the query string (<see cref="Authenticator.ApiKeyQueryParameterName"/>) is shown as "***".
    /// </summary>
    public Uri? RequestUri { get; init; }

    /// <summary>
    /// Gets the request and request-content headers that were sent, keyed case-insensitively.
    /// The values of Authorization and Proxy-Authorization are hidden (only the scheme is shown,
    /// e.g. "Bearer ***"), as is a custom API key header (<see cref="Authenticator.ApiKeyHeaderName"/>),
    /// so the result can be logged safely.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> RequestHeaders { get; init; }
        = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets how long the call took, from sending the request to reading the whole response.
    /// </summary>
    public TimeSpan Elapsed { get; init; }

    /// <summary>
    /// Gets a readable error message for non-success status codes, extracted from the body
    /// (JSON error details are flattened). Null for 2xx responses.
    /// </summary>
    public string? ErrorMessage { get; init; }

    /// <summary>
    /// Gets the reason the body could not be read as <typeparamref name="T"/>, if it could not.
    /// Only set for 2xx responses.
    /// </summary>
    /// <remarks>System.Text.Json ignores JSON properties that <typeparamref name="T"/> does not have. To have a
    /// body of the wrong shape reported here, mark the properties that must be present with
    /// <c>[JsonRequired]</c>.</remarks>
    public string? DeserializationError { get; init; }

    /// <summary>
    /// The serializer options the body was read with, reused by <see cref="TryReadContentAs{TOther}"/>.
    /// </summary>
    internal JsonSerializerOptions? SerializerOptions { get; init; }

    /// <summary>
    /// Returns <see cref="Data"/> when the call succeeded, otherwise throws an <see cref="ApiException"/>.
    /// </summary>
    /// <returns>The deserialized body.</returns>
    /// <exception cref="ApiException">The status code was not 2xx, or the body could not be read as <typeparamref name="T"/>.</exception>
    public T? EnsureSuccess()
    {
        if (!IsSuccessStatusCode)
        {
            throw new ApiException(ErrorMessage ?? $"HTTP {(int)StatusCode} {ReasonPhrase}", StatusCode)
            {
                ResponseContent = RawContent,
                RetryAfter = RetryAfter
            };
        }

        if (DeserializationError is not null)
        {
            throw new ApiException(DeserializationError, StatusCode)
            {
                ResponseContent = RawContent,
                RetryAfter = RetryAfter
            };
        }

        return Data;
    }

    /// <summary>
    /// Tries to read the raw body as another type, for example an error model on a 422 response.
    /// </summary>
    /// <typeparam name="TOther">The type to read the body as.</typeparam>
    /// <param name="value">The deserialized value, or default if the body could not be read.</param>
    /// <returns>True if the body was read successfully.</returns>
    public bool TryReadContentAs<TOther>(out TOther? value)
    {
        value = default;

        if (_rawContent is null && Body is { IsEmptyOrWhiteSpace: false } body)
        {
            try
            {
                value = body.Deserialize(ResponseReader.GetTypeInfo<TOther>(SerializerOptions ?? ResponseReader.DefaultSerializerOptions));
                return value is not null;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        if (string.IsNullOrWhiteSpace(RawContent))
        {
            return false;
        }

        try
        {
            value = JsonSerializer.Deserialize(RawContent, ResponseReader.GetTypeInfo<TOther>(SerializerOptions ?? ResponseReader.DefaultSerializerOptions));
            return value is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
