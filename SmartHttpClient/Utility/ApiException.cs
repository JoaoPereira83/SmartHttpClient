using System.Net;

namespace SmartHttpClient.Utility;

/// <summary>
/// Represents an exception that occurs during API calls.
/// </summary>
public class ApiException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ApiException"/> class.
    /// </summary>
    /// <param name="message">The error message.</param>
    /// <param name="statusCode">The HTTP status code.</param>
    public ApiException(string message, HttpStatusCode statusCode)
        : base(message)
    {
        StatusCode = statusCode;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ApiException"/> class with an inner exception.
    /// </summary>
    /// <param name="message">The error message.</param>
    /// <param name="statusCode">The HTTP status code.</param>
    /// <param name="innerException">The exception that caused this exception.</param>
    public ApiException(string message, HttpStatusCode statusCode, Exception? innerException)
        : base(message, innerException)
    {
        StatusCode = statusCode;
    }

    /// <summary>
    /// Gets or sets the HTTP status code associated with the exception.
    /// </summary>
    public HttpStatusCode StatusCode { get; set; }

    /// <summary>
    /// Gets the raw response body returned by the server, if any.
    /// </summary>
    public string? ResponseContent { get; init; }

    /// <summary>
    /// Gets how long the server asked you to wait before trying again (the Retry-After header), usually sent with
    /// 429 Too Many Requests or 503 Service Unavailable. Null when the server did not say.
    /// </summary>
    public TimeSpan? RetryAfter { get; init; }
}
