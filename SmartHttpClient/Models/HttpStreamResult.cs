using SmartHttpClient.Internal;
using SmartHttpClient.Utility;

using System.Net;

namespace SmartHttpClient.Models;

/// <summary>
/// A response whose body is read as a stream instead of being loaded into memory, for large downloads.
/// Returned by <see cref="IHTTPClientWrapper.SendForStreamAsync(HTTPClientRequest, CancellationToken)"/>.
/// </summary>
/// <remarks>
/// Always dispose the result (use <c>await using</c>): it holds the network connection open until then.
/// Like <see cref="HttpResult{T}"/>, it does not throw for non-success status codes; check
/// <see cref="IsSuccessStatusCode"/> or call <see cref="EnsureSuccessAsync"/>.
/// </remarks>
/// <example>
/// <code>
/// await using var download = await http.SendForStreamAsync(request);
/// await download.EnsureSuccessAsync();
/// await download.SaveToFileAsync(@"C:\downloads\" + download.FileName);
/// </code>
/// </example>
public sealed class HttpStreamResult : IDisposable, IAsyncDisposable
{
    private readonly HttpResponseMessage _response;
    private readonly IDisposable? _owner;
    private bool _disposed;

    internal HttpStreamResult(HttpResponseMessage response, Stream content, IDisposable? owner)
    {
        _response = response;
        _owner = owner;
        Content = content;

        var disposition = response.Content.Headers.ContentDisposition;
        var fileName = disposition?.FileNameStar ?? disposition?.FileName;
        FileName = string.IsNullOrEmpty(fileName) ? null : fileName.Trim('"');

        var headers = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in response.Headers.Concat(response.Content.Headers))
        {
            headers[header.Key] = header.Value.ToList();
        }
        Headers = headers;
    }

    /// <summary>
    /// Gets the HTTP status code returned by the server.
    /// </summary>
    public HttpStatusCode StatusCode => _response.StatusCode;

    /// <summary>
    /// Gets the reason phrase returned by the server.
    /// </summary>
    public string? ReasonPhrase => _response.ReasonPhrase;

    /// <summary>
    /// Gets a value indicating whether the status code was in the 2xx range.
    /// </summary>
    public bool IsSuccessStatusCode => _response.IsSuccessStatusCode;

    /// <summary>
    /// Gets the media type of the response, e.g. "application/pdf".
    /// </summary>
    public string? ContentType => _response.Content.Headers.ContentType?.MediaType;

    /// <summary>
    /// Gets the size of the body in bytes as announced by the server, or null if it did not say
    /// (e.g. a chunked response). Useful for progress bars.
    /// </summary>
    public long? ContentLength => _response.Content.Headers.ContentLength;

    /// <summary>
    /// Gets the file name from the Content-Disposition header, if the server sent one.
    /// </summary>
    public string? FileName { get; }

    /// <summary>
    /// Gets the response and content headers, keyed case-insensitively.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Headers { get; }

    /// <summary>
    /// Gets the response body. It can be read once, from start to end.
    /// </summary>
    public Stream Content { get; }

    /// <summary>
    /// Copies the body to a file, creating or overwriting it.
    /// </summary>
    /// <param name="path">The file to write.</param>
    /// <param name="cancellationToken">A token to cancel the copy.</param>
    public async Task SaveToFileAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 81920, useAsync: true);
        await Content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Throws an <see cref="ApiException"/> when the status code is not 2xx. The error body is read to build
    /// the message, so call this before reading <see cref="Content"/>.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel reading the error body.</param>
    /// <exception cref="ApiException">The status code was not 2xx.</exception>
    public async Task EnsureSuccessAsync(CancellationToken cancellationToken = default)
    {
        if (IsSuccessStatusCode)
        {
            return;
        }

        using var reader = new StreamReader(Content);
        var body = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        throw new ApiException(ResponseReader.BuildErrorMessage(_response, body), StatusCode)
        {
            ResponseContent = body,
            RetryAfter = RateLimits.RetryAfter(_response)
        };
    }

    /// <summary>
    /// Closes the stream and the connection.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Content.Dispose();
        _response.Dispose();
        _owner?.Dispose();
    }

    /// <summary>
    /// Closes the stream and the connection.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await Content.DisposeAsync().ConfigureAwait(false);
        _response.Dispose();
        _owner?.Dispose();
    }
}
