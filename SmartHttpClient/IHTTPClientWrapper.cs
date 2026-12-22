using SmartHttpClient.Internal;
using SmartHttpClient.Models;

using System.Diagnostics;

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

    // The overloads below have default implementations so that existing classes implementing this
    // interface keep compiling. HTTPClientWrapper overrides them with full cancellation support.

    /// <summary>
    /// Sends an HTTP request asynchronously and returns the response.
    /// </summary>
    /// <typeparam name="T">The type of the response.</typeparam>
    /// <param name="request">The HTTP request to send.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>The task representing the asynchronous operation, containing the response.</returns>
    Task<T> SendAsync<T>(HTTPClientRequest request, CancellationToken cancellationToken)
        => SendAsync<T>(request);

    /// <summary>
    /// Sends an HTTP request asynchronously.
    /// </summary>
    /// <param name="request">The HTTP request to send.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>The task representing the asynchronous operation.</returns>
    Task SendAsync(HTTPClientRequest request, CancellationToken cancellationToken)
        => SendAsync(request);

    /// <summary>
    /// Sends the specified HTTP request asynchronously and returns the raw HTTP response message.
    /// </summary>
    /// <param name="request">The HTTP request to send.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>The raw HTTP response message received from the server.</returns>
    Task<HttpResponseMessage> SendAsyncRaw(HTTPClientRequest request, CancellationToken cancellationToken)
        => SendAsyncRaw(request);

    /// <summary>
    /// Sends an HTTP request and returns the full outcome, like Postman: status code, headers, raw body,
    /// timing and the body read as <typeparamref name="T"/> when possible.
    /// Does not throw for non-success status codes or for bodies that cannot be read as <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The type to read the response body as.</typeparam>
    /// <param name="request">The HTTP request to send.</param>
    /// <returns>The result of the call.</returns>
    Task<HttpResult<T>> SendForResultAsync<T>(HTTPClientRequest request)
        => SendForResultAsync<T>(request, CancellationToken.None);

    /// <summary>
    /// Sends an HTTP request and returns the full outcome, like Postman: status code, headers, raw body,
    /// timing and the body read as <typeparamref name="T"/> when possible.
    /// Does not throw for non-success status codes or for bodies that cannot be read as <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The type to read the response body as.</typeparam>
    /// <param name="request">The HTTP request to send.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>The result of the call.</returns>
    async Task<HttpResult<T>> SendForResultAsync<T>(HTTPClientRequest request, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        using var response = await SendAsyncRaw(request, cancellationToken).ConfigureAwait(false);

        return await ResponseReader.BuildResultAsync<T>(
            response, request, request.JsonSerializerOptions ?? ResponseReader.DefaultSerializerOptions, stopwatch, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends an HTTP request and returns the body as a stream, without loading it into memory. Use this for large
    /// downloads. Dispose the result to release the connection.
    /// Does not throw for non-success status codes.
    /// </summary>
    /// <param name="request">The HTTP request to send.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>The streamed response.</returns>
    async Task<HttpStreamResult> SendForStreamAsync(HTTPClientRequest request, CancellationToken cancellationToken = default)
    {
        // Implementations written before this method existed only have SendAsyncRaw, which reads the whole body;
        // HTTPClientWrapper overrides this to stream.
        var response = await SendAsyncRaw(request, cancellationToken).ConfigureAwait(false);

        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return new HttpStreamResult(response, stream, owner: null);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Sends an HTTP request and reads the response as a stream of Server-Sent Events, the format AI services use to
    /// stream their answers. See <see cref="HTTPClientWrapper.SendForEventsAsync{T}(HTTPClientRequest, CancellationToken)"/>.
    /// </summary>
    /// <typeparam name="T">The type of each event's data.</typeparam>
    /// <param name="request">The HTTP request to send.</param>
    /// <param name="cancellationToken">A token to cancel the request or stop reading.</param>
    /// <returns>The events, as they arrive.</returns>
    IAsyncEnumerable<ServerSentEvent<T>> SendForEventsAsync<T>(HTTPClientRequest request, CancellationToken cancellationToken = default)
        // Implementations written before this method existed get it built on SendForStreamAsync.
        => StreamReaders.ReadEventsAsync<T>(
            ct => SendForStreamAsync(request, ct),
            request.JsonSerializerOptions ?? ResponseReader.DefaultSerializerOptions,
            cancellationToken);

    /// <summary>
    /// Sends an HTTP request and reads a JSON array or newline-delimited JSON one item at a time as it arrives.
    /// See <see cref="HTTPClientWrapper.SendForItemsAsync{T}(HTTPClientRequest, CancellationToken)"/>.
    /// </summary>
    /// <typeparam name="T">The type of each item.</typeparam>
    /// <param name="request">The HTTP request to send.</param>
    /// <param name="cancellationToken">A token to cancel the request or stop reading.</param>
    /// <returns>The items, as they arrive.</returns>
    IAsyncEnumerable<T> SendForItemsAsync<T>(HTTPClientRequest request, CancellationToken cancellationToken = default)
        => StreamReaders.ReadItemsAsync<T>(
            ct => SendForStreamAsync(request, ct),
            request.JsonSerializerOptions ?? ResponseReader.DefaultSerializerOptions,
            cancellationToken);
}
