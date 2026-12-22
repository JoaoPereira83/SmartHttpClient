using System.Net;

namespace SmartHttpClient.Utility;

/// <summary>
/// Exception thrown when an HTTP request times out.
/// </summary>
public class HttpTimeoutException : ApiException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="HttpTimeoutException"/> class.
    /// </summary>
    /// <param name="message">The error message.</param>
    public HttpTimeoutException(string message)
        : base(message, HttpStatusCode.RequestTimeout)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpTimeoutException"/> class with an inner exception.
    /// </summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The exception that caused the timeout.</param>
    public HttpTimeoutException(string message, Exception? innerException)
        : base(message, HttpStatusCode.RequestTimeout, innerException)
    {
    }
}
