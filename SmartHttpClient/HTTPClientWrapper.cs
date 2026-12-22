using SmartHttpClient.Enum;
using SmartHttpClient.Helpers;
using SmartHttpClient.Internal;
using SmartHttpClient.Models;
using SmartHttpClient.Utility;

using System.Net.Http.Headers;
using System.Net.Mime;
using System.Text.Json;
using System.Diagnostics;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace SmartHttpClient;

/// <summary>
/// Default implementation of <see cref="IHTTPClientWrapper"/> built on <see cref="IHttpClientFactory"/>.
/// </summary>
public class HTTPClientWrapper : IHTTPClientWrapper
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SmartHttpClientOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="HTTPClientWrapper"/> class with default settings.
    /// </summary>
    /// <param name="httpClientFactory">The factory used to create <see cref="HttpClient"/> instances.</param>
    public HTTPClientWrapper(IHttpClientFactory httpClientFactory)
        : this(httpClientFactory, Options.Create(new SmartHttpClientOptions()))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="HTTPClientWrapper"/> class with the given settings.
    /// Dependency injection uses this constructor; configure the settings with
    /// <see cref="SmartHttpClientServiceRegistration.AddSmartHttpClientServices(IServiceCollection, Action{SmartHttpClientOptions})"/>.
    /// </summary>
    /// <param name="httpClientFactory">The factory used to create <see cref="HttpClient"/> instances.</param>
    /// <param name="options">The settings that apply to every request.</param>
    public HTTPClientWrapper(IHttpClientFactory httpClientFactory, IOptions<SmartHttpClientOptions> options)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(options);

        _httpClientFactory = httpClientFactory;
        _options = options.Value ?? new SmartHttpClientOptions();
    }

    /// <summary>
    /// Picks the JSON settings for a request: the request's own, then the global ones, then the library default.
    /// </summary>
    private JsonSerializerOptions GetSerializerOptions(HTTPClientRequest request)
        => request.JsonSerializerOptions ?? _options.JsonSerializerOptions ?? ResponseReader.DefaultSerializerOptions;

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Sends an HTTP request and returns the deserialized response.
    /// </summary>
    /// <typeparam name="T">The type to deserialize the response content to.</typeparam>
    /// <param name="request">The HTTP request details.</param>
    /// <returns>The deserialized response.</returns>
    /// <exception cref="ApiException">The server returned a non-success status code.</exception>
    /// <exception cref="HttpTimeoutException">The request timed out.</exception>
    public Task<T> SendAsync<T>(HTTPClientRequest request)
        => SendAsync<T>(request, CancellationToken.None);

    /// <summary>
    /// Sends an HTTP request and returns the deserialized response.
    /// </summary>
    /// <typeparam name="T">The type to deserialize the response content to.</typeparam>
    /// <param name="request">The HTTP request details.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>The deserialized response.</returns>
    /// <exception cref="ApiException">The server returned a non-success status code.</exception>
    /// <exception cref="HttpTimeoutException">The request timed out.</exception>
    /// <exception cref="OperationCanceledException">The <paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task<T> SendAsync<T>(HTTPClientRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            using var response = await SendCoreAsync(request, cancellationToken).ConfigureAwait(false);

            await HandleErrorsAsync(response, cancellationToken).ConfigureAwait(false);

            return await DeserializeResponseContentAsync<T>(response, GetSerializerOptions(request), cancellationToken).ConfigureAwait(false);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // The caller did not cancel, so the cancellation came from HttpClient.Timeout.
            throw new HttpTimeoutException("Request timed out.", ex);
        }
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Sends an HTTP request using the specified request parameters and returns the raw HTTP response message.
    /// </summary>
    /// <remarks>The caller is responsible for disposing the returned <see cref="HttpResponseMessage"/> object. This
    /// method does not perform any response content processing or error handling beyond what is provided by <see
    /// cref="HttpClient.SendAsync(HttpRequestMessage)"/>.</remarks>
    /// <param name="request">The HTTP request parameters, including method, URI, headers, and content, to use when sending the request. Cannot be
    /// null.</param>
    /// <returns>A task that represents the asynchronous operation. The task result contains the HTTP response message returned by
    /// the server.</returns>
    public Task<HttpResponseMessage> SendAsyncRaw(HTTPClientRequest request)
        => SendAsyncRaw(request, CancellationToken.None);

    /// <summary>
    /// Sends an HTTP request using the specified request parameters and returns the raw HTTP response message.
    /// </summary>
    /// <remarks>The caller is responsible for disposing the returned <see cref="HttpResponseMessage"/> object. This
    /// method does not perform any response content processing or error handling.</remarks>
    /// <param name="request">The HTTP request parameters. Cannot be null.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>The HTTP response message returned by the server.</returns>
    public Task<HttpResponseMessage> SendAsyncRaw(HTTPClientRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendCoreAsync(request, cancellationToken);
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Sends an HTTP request and throws if the server returns a non-success status code.
    /// </summary>
    /// <param name="request">The HTTP request details.</param>
    /// <exception cref="ApiException">The server returned a non-success status code.</exception>
    /// <exception cref="HttpTimeoutException">The request timed out.</exception>
    public Task SendAsync(HTTPClientRequest request)
        => SendAsync(request, CancellationToken.None);

    /// <summary>
    /// Sends an HTTP request and throws if the server returns a non-success status code.
    /// </summary>
    /// <param name="request">The HTTP request details.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <exception cref="ApiException">The server returned a non-success status code.</exception>
    /// <exception cref="HttpTimeoutException">The request timed out.</exception>
    /// <exception cref="OperationCanceledException">The <paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task SendAsync(HTTPClientRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            using var response = await SendCoreAsync(request, cancellationToken).ConfigureAwait(false);

            await HandleErrorsAsync(response, cancellationToken).ConfigureAwait(false);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HttpTimeoutException("Request timed out.", ex);
        }
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Sends an HTTP request and returns the full outcome, like Postman: status code, headers, raw body,
    /// timing and the body read as <typeparamref name="T"/> when possible.
    /// </summary>
    /// <remarks>Does not throw for non-success status codes (4xx, 5xx) or for bodies that cannot be read as
    /// <typeparamref name="T"/>; check <see cref="HttpResult{T}.IsSuccess"/> instead. Timeouts and network failures
    /// still throw, because there is no response to return.</remarks>
    /// <typeparam name="T">The type to read the response body as.</typeparam>
    /// <param name="request">The HTTP request details.</param>
    /// <returns>The result of the call.</returns>
    /// <exception cref="HttpTimeoutException">The request timed out.</exception>
    /// <exception cref="HttpRequestException">The server could not be reached.</exception>
    public Task<HttpResult<T>> SendForResultAsync<T>(HTTPClientRequest request)
        => SendForResultAsync<T>(request, CancellationToken.None);

    /// <summary>
    /// Sends an HTTP request and returns the full outcome, like Postman: status code, headers, raw body,
    /// timing and the body read as <typeparamref name="T"/> when possible.
    /// </summary>
    /// <remarks>Does not throw for non-success status codes (4xx, 5xx) or for bodies that cannot be read as
    /// <typeparamref name="T"/>; check <see cref="HttpResult{T}.IsSuccess"/> instead. Timeouts, network failures and
    /// cancellation still throw, because there is no response to return.</remarks>
    /// <typeparam name="T">The type to read the response body as.</typeparam>
    /// <param name="request">The HTTP request details.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>The result of the call.</returns>
    /// <exception cref="HttpTimeoutException">The request timed out.</exception>
    /// <exception cref="HttpRequestException">The server could not be reached.</exception>
    /// <exception cref="OperationCanceledException">The <paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task<HttpResult<T>> SendForResultAsync<T>(HTTPClientRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var stopwatch = Stopwatch.StartNew();

            using var response = await SendCoreAsync(request, cancellationToken).ConfigureAwait(false);

            return await ResponseReader.BuildResultAsync<T>(response, request, GetSerializerOptions(request), stopwatch, cancellationToken).ConfigureAwait(false);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HttpTimeoutException("Request timed out.", ex);
        }
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Sends an HTTP request and returns the body as a stream, without loading it into memory. Use this for large
    /// downloads. The timeout applies until the response headers arrive, not to reading the body.
    /// </summary>
    /// <remarks>Dispose the result (<c>await using</c>) to release the connection. Does not throw for non-success
    /// status codes; check <see cref="HttpStreamResult.IsSuccessStatusCode"/> or call
    /// <see cref="HttpStreamResult.EnsureSuccessAsync"/>.</remarks>
    /// <param name="request">The HTTP request details.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>The streamed response.</returns>
    /// <exception cref="HttpTimeoutException">No response headers arrived within the timeout.</exception>
    /// <exception cref="HttpRequestException">The server could not be reached.</exception>
    public Task<HttpStreamResult> SendForStreamAsync(HTTPClientRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendForStreamCoreAsync(request, MediaTypeNames.Application.Json, cancellationToken);
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Sends an HTTP request and reads the response as a stream of Server-Sent Events, the format AI services such as
    /// OpenAI, Anthropic Claude and Google Gemini use to stream their answers word by word. Each event's data is read
    /// as JSON into <typeparamref name="T"/> (or returned as-is when <typeparamref name="T"/> is string).
    /// </summary>
    /// <remarks>
    /// <para>Events are returned as they arrive. The stream ends when the server closes it, or at a "[DONE]" event
    /// (the OpenAI convention). An event whose data cannot be read as <typeparamref name="T"/> is still returned, with
    /// <see cref="ServerSentEvent{T}.DeserializationError"/> set, so one odd event does not end the stream.</para>
    /// <para>The request is sent when you start enumerating. The timeout applies until the response headers arrive,
    /// not to the whole stream. Sends "Accept: text/event-stream" unless you set an Accept header.</para>
    /// </remarks>
    /// <example>
    /// <code>
    /// await foreach (var chunk in http.SendForEventsAsync&lt;ChatChunk&gt;(request, cancellationToken))
    /// {
    ///     Console.Write(chunk.Data?.Text);
    /// }
    /// </code>
    /// </example>
    /// <typeparam name="T">The type of each event's data.</typeparam>
    /// <param name="request">The HTTP request details.</param>
    /// <param name="cancellationToken">A token to cancel the request or stop reading.</param>
    /// <returns>The events, as they arrive.</returns>
    /// <exception cref="ApiException">The server returned a non-success status code.</exception>
    /// <exception cref="HttpTimeoutException">No response headers arrived within the timeout.</exception>
    public IAsyncEnumerable<ServerSentEvent<T>> SendForEventsAsync<T>(HTTPClientRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return StreamReaders.ReadEventsAsync<T>(
            ct => SendForStreamCoreAsync(request, "text/event-stream", ct),
            GetSerializerOptions(request),
            cancellationToken);
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Sends an HTTP request and reads a list of JSON items one at a time as they arrive, instead of waiting for the
    /// whole list. Handles a JSON array ("[{...},{...}]") and newline-delimited JSON, one object per line (NDJSON or
    /// JSON Lines, used by Ollama and many bulk-export APIs).
    /// </summary>
    /// <remarks>
    /// Memory use stays flat however long the list is. The request is sent when you start enumerating. The timeout
    /// applies until the response headers arrive. An item that cannot be read as <typeparamref name="T"/> throws
    /// <see cref="JsonException"/>, as <see cref="SendAsync{T}(HTTPClientRequest)"/> does.
    /// </remarks>
    /// <example>
    /// <code>
    /// await foreach (var order in http.SendForItemsAsync&lt;Order&gt;(request, cancellationToken))
    /// {
    ///     await ProcessAsync(order);
    /// }
    /// </code>
    /// </example>
    /// <typeparam name="T">The type of each item.</typeparam>
    /// <param name="request">The HTTP request details.</param>
    /// <param name="cancellationToken">A token to cancel the request or stop reading.</param>
    /// <returns>The items, as they arrive.</returns>
    /// <exception cref="ApiException">The server returned a non-success status code.</exception>
    /// <exception cref="HttpTimeoutException">No response headers arrived within the timeout.</exception>
    public IAsyncEnumerable<T> SendForItemsAsync<T>(HTTPClientRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return StreamReaders.ReadItemsAsync<T>(
            ct => SendForStreamCoreAsync(request, MediaTypeNames.Application.Json, ct),
            GetSerializerOptions(request),
            cancellationToken);
    }

    // ----------------------------------------------------------------------------------------

    private async Task<HttpStreamResult> SendForStreamCoreAsync(HTTPClientRequest request, string defaultAccept, CancellationToken cancellationToken)
    {

        // The client must outlive this method: disposing it would cancel the body still being streamed.
        var httpClient = CreateHttpClient(request);

        try
        {
            var response = await SendWithClientAsync(httpClient, request, HttpCompletionOption.ResponseHeadersRead, defaultAccept, cancellationToken)
                .ConfigureAwait(false);

            try
            {
                var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                return new HttpStreamResult(response, stream, httpClient);
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            httpClient.Dispose();
            throw new HttpTimeoutException("Request timed out.", ex);
        }
        catch
        {
            httpClient.Dispose();
            throw;
        }
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Creates the client and request message and sends the request, reading the whole response body.
    /// </summary>
    /// <param name="request">The HTTP request details.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <returns>The HTTP response message.</returns>
    private async Task<HttpResponseMessage> SendCoreAsync(HTTPClientRequest request, CancellationToken cancellationToken)
    {
        using var httpClient = CreateHttpClient(request);

        return await SendWithClientAsync(httpClient, request, HttpCompletionOption.ResponseContentRead, MediaTypeNames.Application.Json, cancellationToken).ConfigureAwait(false);
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Builds the request message, runs the hooks and sends the request with the given client.
    /// </summary>
    /// <param name="httpClient">The client to send with. The caller owns it.</param>
    /// <param name="request">The HTTP request details.</param>
    /// <param name="completionOption">Whether to wait for the whole body or only the headers.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    /// <param name="defaultAccept">The Accept media type to send when the request sets none.</param>
    /// <returns>The HTTP response message.</returns>
    private async Task<HttpResponseMessage> SendWithClientAsync(
        HttpClient httpClient,
        HTTPClientRequest request,
        HttpCompletionOption completionOption,
        string defaultAccept,
        CancellationToken cancellationToken)
    {
        httpClient.Timeout = GetTimeout(request, httpClient);

        var requestMessage = BuildRequestMessage(request, GetSerializerOptions(request), defaultAccept);

        if (_options.HttpVersion is { } version)
        {
            requestMessage.Version = version;
            requestMessage.VersionPolicy = _options.HttpVersionPolicy;
        }

        if (_options.EnableCompression)
        {
            Compression.RequestCompression(requestMessage);
        }

        try
        {
            if (_options.OnSendingRequest is { } onSending)
            {
                await onSending(requestMessage, cancellationToken).ConfigureAwait(false);
            }

            var response = await httpClient.SendAsync(requestMessage, completionOption, cancellationToken).ConfigureAwait(false);

            // Handlers normally set this already; make sure the sent request is always available for HttpResult.
            response.RequestMessage ??= requestMessage;

            if (_options.EnableCompression)
            {
                Compression.DecompressResponse(response);
            }

            if (_options.OnResponseReceived is { } onReceived)
            {
                try
                {
                    await onReceived(response, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    response.Dispose();
                    throw;
                }
            }

            return response;
        }
        finally
        {
            // Disposing a request message only disposes its content. When that content is the caller's
            // HTTPClientRequest.HttpContent, leave it alone so the same request can be sent again (e.g. a retry).
            bool contentOwnedByCaller = request.HttpContent is not null
                && ReferenceEquals(requestMessage.Content, request.HttpContent);

            if (!contentOwnedByCaller)
            {
                requestMessage.Dispose();
            }
        }
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Creates the HttpClient for a request: the named client from <see cref="HTTPClientRequest.ClientName"/> or
    /// <see cref="SmartHttpClientOptions.DefaultClientName"/>, otherwise the default client.
    /// </summary>
    /// <remarks>The default client's default request headers are cleared, as in earlier versions. A named client
    /// keeps everything configured for it (base address, default headers, handlers such as retries).</remarks>
    /// <param name="request">The HTTP request details.</param>
    /// <returns>The HttpClient instance.</returns>
    private HttpClient CreateHttpClient(HTTPClientRequest request)
    {
        var name = request.ClientName ?? _options.DefaultClientName ?? Options.DefaultName;
        var client = _httpClientFactory.CreateClient(name);

        if (name == Options.DefaultName)
        {
            client.DefaultRequestHeaders.Clear();
        }

        return client;
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Gets the timeout value for the HTTP request.
    /// </summary>
    /// <param name="request">The HTTP request details.</param>
    /// <param name="httpClient">The HttpClient instance.</param>
    /// <returns>The timeout value for the HTTP request.</returns>
    private static TimeSpan GetTimeout(HTTPClientRequest request, HttpClient httpClient)
    {
        return request.Timeout != default ? request.Timeout : httpClient.Timeout;
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Builds and configures an instance of HttpRequestMessage based on the provided HTTPClientRequest.
    /// </summary>
    /// <remarks>All headers are set on the request message rather than on the shared client, so each header
    /// is sent exactly once.</remarks>
    /// <param name="request">The HTTPClientRequest object.</param>
    /// <param name="serializerOptions">The JSON settings used to write the request body.</param>
    /// <param name="defaultAccept">The Accept media type to send when the request sets none.</param>
    /// <returns>The configured instance of HttpRequestMessage.</returns>
    private static HttpRequestMessage BuildRequestMessage(HTTPClientRequest request, JsonSerializerOptions serializerOptions, string defaultAccept)
    {
        var requestMessage = new HttpRequestMessage
        {
            Method = request.Method,
            RequestUri = BuildEndpointUri(request),
        };

        // The body is set first so that custom content headers (e.g. Content-Type) are applied to it.
        AddRequestBody(requestMessage, request, serializerOptions);
        AddHttpContent(requestMessage, request);
        ApplyHeaders(requestMessage, request);
        ApplyAcceptHeader(requestMessage, defaultAccept);
        ApplyAuthentication(requestMessage, request);

        return requestMessage;
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Adds the request body to the HttpRequestMessage, serialized as JSON.
    /// </summary>
    /// <param name="requestMessage">The request message.</param>
    /// <param name="request">The HTTPClientRequest object.</param>
    /// <param name="serializerOptions">The JSON settings used to write the body.</param>
    private static void AddRequestBody(HttpRequestMessage requestMessage, HTTPClientRequest request, JsonSerializerOptions serializerOptions)
    {
        if (request.RequestBody is null)
        {
            return;
        }

        // Serialized straight to UTF-8 bytes: no intermediate string, and the length is known so the body is not chunked.
        var json = JsonSerializer.SerializeToUtf8Bytes(request.RequestBody, ResponseReader.GetTypeInfo(serializerOptions, request.RequestBody.GetType()));
        requestMessage.Content = new ByteArrayContent(json)
        {
            Headers =
            {
                ContentType = new MediaTypeHeaderValue(MediaTypeNames.Application.Json),
            }
        };
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Adds the HttpContent to the HttpRequestMessage. Takes precedence over <see cref="HTTPClientRequest.RequestBody"/>.
    /// </summary>
    /// <param name="requestMessage">The request message.</param>
    /// <param name="request">The HTTPClientRequest object.</param>
    private static void AddHttpContent(HttpRequestMessage requestMessage, HTTPClientRequest request)
    {
        if (request.HttpContent is not null)
        {
            requestMessage.Content = request.HttpContent;
        }
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Adds all custom headers to the request message, as request or content headers as appropriate.
    /// </summary>
    /// <remarks>Headers are first added to the request headers collection. If a header cannot be added as a request
    /// header, it is added to the content headers instead. If the request has no content, an empty ByteArrayContent is
    /// created to allow content headers to be set.</remarks>
    /// <param name="requestMessage">The request message.</param>
    /// <param name="request">The HTTPClientRequest containing the headers.</param>
    private static void ApplyHeaders(HttpRequestMessage requestMessage, HTTPClientRequest request)
    {
        if (request.Headers is null || request.Headers.Count == 0)
        {
            return;
        }

        foreach (var header in request.Headers)
        {
            if (requestMessage.Headers.TryAddWithoutValidation(header.Key, header.Value))
            {
                continue;
            }

            // Content headers such as Content-Type replace any existing value rather than adding a second one.
            requestMessage.Content ??= new ByteArrayContent([]);
            requestMessage.Content.Headers.Remove(header.Key);
            requestMessage.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Adds "Accept: application/json" unless the caller supplied their own Accept header.
    /// </summary>
    /// <param name="requestMessage">The request message.</param>
    /// <param name="defaultAccept">The Accept media type to send when the request sets none.</param>
    private static void ApplyAcceptHeader(HttpRequestMessage requestMessage, string defaultAccept)
    {
        if (requestMessage.Headers.Accept.Count == 0)
        {
            requestMessage.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(defaultAccept));
        }
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Applies the request's authenticator. Headers passed explicitly in <see cref="HTTPClientRequest.Headers"/>
    /// take precedence, as in previous versions.
    /// </summary>
    /// <remarks>An API key goes in a custom header and/or the query string when
    /// <see cref="Authenticator.ApiKeyHeaderName"/> or <see cref="Authenticator.ApiKeyQueryParameterName"/> is set
    /// (the query string is handled in <see cref="BuildEndpointUri"/>); otherwise it is sent as
    /// "Authorization: ApiKey {key}" as in previous versions.</remarks>
    /// <param name="requestMessage">The request message.</param>
    /// <param name="request">The HTTPClientRequest object.</param>
    private static void ApplyAuthentication(HttpRequestMessage requestMessage, HTTPClientRequest request)
    {
        var authenticator = request.Authenticator;

        if (authenticator is null)
        {
            return;
        }

        if (authenticator.Auth == AuthenticationMethod.ApiKey && UsesCustomApiKeyPlacement(authenticator))
        {
            if (!string.IsNullOrEmpty(authenticator.ApiKeyHeaderName)
                && !requestMessage.Headers.Contains(authenticator.ApiKeyHeaderName))
            {
                requestMessage.Headers.TryAddWithoutValidation(authenticator.ApiKeyHeaderName, authenticator.ApiKey);
            }

            return;
        }

        if (requestMessage.Headers.Authorization is not null)
        {
            return;
        }

        requestMessage.Headers.Authorization = authenticator.Auth switch
        {
            AuthenticationMethod.None => null,
            AuthenticationMethod.Basic => new AuthenticationHeaderValue(
                AuthenticationMethod.Basic.ToString(),
                EncodeAndDecodeBase64.Base64Encode($"{authenticator.Username}:{authenticator.Password}")),
            AuthenticationMethod.Bearer => new AuthenticationHeaderValue(AuthenticationMethod.Bearer.ToString(), authenticator.AccessToken),
            AuthenticationMethod.ApiKey => new AuthenticationHeaderValue(AuthenticationMethod.ApiKey.ToString(), authenticator.ApiKey),
            _ => throw new ArgumentOutOfRangeException(nameof(request), authenticator.Auth, "Invalid authorization type.")
        };
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Whether an API key authenticator asks for a custom header or query parameter.
    /// </summary>
    private static bool UsesCustomApiKeyPlacement(Authenticator authenticator)
        => !string.IsNullOrEmpty(authenticator.ApiKeyHeaderName) || !string.IsNullOrEmpty(authenticator.ApiKeyQueryParameterName);

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Constructs the endpoint URL: fills in <see cref="HTTPClientRequest.PathParameters"/>, then adds query parameters
    /// (and an API key, if configured for the query string). Relative URLs are kept relative, so a named client's
    /// base address is applied by HttpClient.
    /// </summary>
    /// <param name="request">The HTTPClientRequest object.</param>
    /// <returns>The constructed endpoint URI.</returns>
    private static Uri BuildEndpointUri(HTTPClientRequest request)
    {
        var endpointUri = request.BaseUri;
        var authenticator = request.Authenticator;
        bool addApiKey = authenticator is { Auth: AuthenticationMethod.ApiKey }
            && !string.IsNullOrEmpty(authenticator.ApiKeyQueryParameterName);

        if (request.EndpointParams is null && request.PathParameters is null && !addApiKey)
        {
            return endpointUri;
        }

        var url = request.PathParameters is null
            ? endpointUri.ToString()
            : PathTemplate.Fill(endpointUri.OriginalString, QueryValues.Read(request.PathParameters, QueryStringFormat.Invariant));

        if (request.EndpointParams is not null)
        {
            url = Query.AddQueryString(url, QueryValues.Read(request.EndpointParams, request.QueryStringFormat));
        }

        if (addApiKey)
        {
            url = Query.AddQueryString(url, authenticator!.ApiKeyQueryParameterName!, authenticator.ApiKey ?? string.Empty);
        }

        return new Uri(url, UriKind.RelativeOrAbsolute);
    }

    // ----------------------------------------------------------------------------------------

    ///<summary>
    /// Deserializes the response content of an HTTP request.
    ///</summary>
    /// <typeparam name="T">The type to deserialize the response content to.</typeparam>
    /// <param name="response">The HttpResponseMessage object.</param>
    /// <param name="serializerOptions">The JSON settings used to read the body.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The deserialized response, or default when the content is neither JSON nor a file.</returns>
    private static async Task<T> DeserializeResponseContentAsync<T>(HttpResponseMessage response, JsonSerializerOptions serializerOptions, CancellationToken cancellationToken)
    {
        var content = response.Content;

        if (ResponseReader.IsJsonMediaType(content.Headers.ContentType?.MediaType))
        {
            return await ResponseReader.DeserializeJsonContentAsync<T>(content, serializerOptions, cancellationToken).ConfigureAwait(false);
        }

        if (content.Headers.ContentDisposition is not null)
        {
            var fileResponse = await ResponseReader.GetFileResponseAsync(content, cancellationToken).ConfigureAwait(false);
            return (T)(object)fileResponse;
        }

        return default!;
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Throws an <see cref="ApiException"/> when the response has a non-success status code.
    /// </summary>
    /// <param name="response">The HttpResponseMessage object.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <exception cref="ApiException">The response has a non-success status code.</exception>
    private static async Task HandleErrorsAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string responseContent = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        throw new ApiException(ResponseReader.BuildErrorMessage(response, responseContent), response.StatusCode)
        {
            ResponseContent = responseContent,
            RetryAfter = RateLimits.RetryAfter(response)
        };
    }
}
