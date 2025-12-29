namespace SmartHttpClient;

/// <summary>
/// Represents an interface for an HTTP client service.
/// </summary>
public interface IHTTPClientWrapper
{
    /// <summary>
    /// Sends an HTTP request asynchronously and returns the response.
    /// </summary>
    /// <typeparam name="T">The type of the response.</typeparam>
    /// <param name="request">The HTTP request to send.</param>
    /// <returns>The task representing the asynchronous operation, containing the response.</returns>
    Task<T> SendAsync<T>(HTTPClientRequest request);

    /// <summary>
    /// Sends an HTTP request asynchronously.
    /// </summary>
    /// <param name="request">The HTTP request to send.</param>
    /// <returns>The task representing the asynchronous operation.</returns>
    Task SendAsync(HTTPClientRequest request);

    /// <summary>
	/// Sends the specified HTTP request asynchronously and returns the raw HTTP response message.
	/// </summary>
	/// <param name="request">The HTTP request to send. Must contain all necessary headers, method, and content for the request.</param>
	/// <returns>A task that represents the asynchronous operation. The task result contains the raw HTTP response message received
	/// from the server.</returns>
    Task<HttpResponseMessage> SendAsyncRaw(HTTPClientRequest request);
}
