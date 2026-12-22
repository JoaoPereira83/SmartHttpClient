using System.Text.Json;

namespace SmartHttpClient;

/// <summary>
/// Settings that apply to every request sent by <see cref="HTTPClientWrapper"/>.
/// Configure them with <see cref="SmartHttpClientServiceRegistration.AddSmartHttpClientServices(Microsoft.Extensions.DependencyInjection.IServiceCollection, Action{SmartHttpClientOptions})"/>.
/// </summary>
public class SmartHttpClientOptions
{
    /// <summary>
    /// Gets or sets the JSON settings used to write request bodies and read responses.
    /// When null, the library default is used (PascalCase property names, case-insensitive reading,
    /// nulls not written), as in earlier versions. A request can override this with
    /// <see cref="HTTPClientRequest.JsonSerializerOptions"/>.
    /// </summary>
    /// <example>
    /// Send camelCase JSON and enums as strings:
    /// <code>
    /// services.AddSmartHttpClientServices(options =>
    /// {
    ///     options.JsonSerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
    ///     {
    ///         Converters = { new JsonStringEnumConverter() }
    ///     };
    /// });
    /// </code>
    /// </example>
    public JsonSerializerOptions? JsonSerializerOptions { get; set; }

    /// <summary>
    /// Gets or sets the named client used when a request does not set <see cref="HTTPClientRequest.ClientName"/>.
    /// When null, the default (unnamed) client is used, as in earlier versions.
    /// </summary>
    public string? DefaultClientName { get; set; }

    /// <summary>
    /// Gets or sets a hook that runs just before each request is sent, like a Postman pre-request script.
    /// It can read or change the request, e.g. add a correlation ID or a freshly fetched token.
    /// </summary>
    /// <example>
    /// <code>
    /// options.OnSendingRequest = (request, cancellationToken) =>
    /// {
    ///     request.Headers.Add("X-Correlation-Id", Guid.NewGuid().ToString());
    ///     return Task.CompletedTask;
    /// };
    /// </code>
    /// </example>
    public Func<HttpRequestMessage, CancellationToken, Task>? OnSendingRequest { get; set; }

    /// <summary>
    /// Gets or sets a hook that runs when each response arrives, before SmartHttpClient reads it, e.g. to log
    /// failures in one place. Exceptions thrown by the hook are passed to the caller.
    /// </summary>
    /// <example>
    /// <code>
    /// options.OnResponseReceived = (response, cancellationToken) =>
    /// {
    ///     if (!response.IsSuccessStatusCode)
    ///         logger.LogWarning("{Method} {Url} returned {Status}", response.RequestMessage?.Method,
    ///             response.RequestMessage?.RequestUri, (int)response.StatusCode);
    ///     return Task.CompletedTask;
    /// };
    /// </code>
    /// </example>
    public Func<HttpResponseMessage, CancellationToken, Task>? OnResponseReceived { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to ask servers for compressed responses (gzip, deflate or Brotli) and
    /// decompress them automatically. JSON typically shrinks by 70-90%, so large responses download much faster.
    /// Off by default. In Blazor WebAssembly the browser already does this, so the setting has no effect there.
    /// </summary>
    /// <remarks>
    /// Works with every client, named or not, without changing handlers shared with the rest of the app. The response
    /// your code sees is already decompressed, and its Content-Encoding header is removed, as with
    /// <see cref="HttpClientHandler.AutomaticDecompression"/>.
    /// </remarks>
    public bool EnableCompression { get; set; }

    /// <summary>
    /// Gets or sets the HTTP version to request, e.g. <see cref="System.Net.HttpVersion.Version20"/> (HTTP/2) or
    /// <see cref="System.Net.HttpVersion.Version30"/> (HTTP/3). These send many requests over one connection at the
    /// same time instead of queueing them, which helps apps that make many calls in parallel. When null (the default),
    /// HttpClient's default (HTTP/1.1) is used.
    /// </summary>
    /// <remarks>
    /// With the default <see cref="HttpVersionPolicy"/>, a server or platform that does not support the version falls
    /// back to an older one, so turning this on is safe. Browsers (Blazor WebAssembly) choose the version themselves.
    /// </remarks>
    public Version? HttpVersion { get; set; }

    /// <summary>
    /// Gets or sets how <see cref="HttpVersion"/> is applied. The default,
    /// <see cref="System.Net.Http.HttpVersionPolicy.RequestVersionOrLower"/>, falls back to an older version when the
    /// requested one is not available.
    /// </summary>
    public HttpVersionPolicy HttpVersionPolicy { get; set; } = HttpVersionPolicy.RequestVersionOrLower;
}
