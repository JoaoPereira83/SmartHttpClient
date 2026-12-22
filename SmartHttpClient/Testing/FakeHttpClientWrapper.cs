using SmartHttpClient.Internal;

using Microsoft.Extensions.Options;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Mime;
using System.Text;
using System.Text.Json;

namespace SmartHttpClient.Testing;

/// <summary>
/// An <see cref="IHTTPClientWrapper"/> for unit tests that returns canned responses instead of calling a server.
/// It is the real <see cref="HTTPClientWrapper"/> with the network replaced, so headers, authentication, query strings,
/// error handling and deserialization behave exactly as in production.
/// </summary>
/// <example>
/// <code>
/// var http = new FakeHttpClientWrapper();
/// http.When(HttpMethod.Get, "https://api.example.com/people/1").RespondJson(new Person { Name = "Ana" });
/// http.When(HttpMethod.Post, "/people").Respond(HttpStatusCode.UnprocessableEntity,
///     """{"errors":{"Age":["Must be over 18"]}}""", "application/problem+json");
///
/// var service = new PeopleService(http);   // your class that takes IHTTPClientWrapper
/// ...
/// Assert.Single(http.Requests);
/// </code>
/// </example>
public sealed class FakeHttpClientWrapper : HTTPClientWrapper
{
    private readonly FakeHandler _handler;

    /// <summary>
    /// Creates a fake with default settings.
    /// </summary>
    /// <param name="baseAddress">Base address for requests with a relative <see cref="HTTPClientRequest.BaseUri"/>.</param>
    public FakeHttpClientWrapper(Uri? baseAddress = null)
        : this(new SmartHttpClientOptions(), baseAddress)
    {
    }

    /// <summary>
    /// Creates a fake with the given settings, e.g. the same JSON settings as your application.
    /// </summary>
    /// <param name="options">The settings.</param>
    /// <param name="baseAddress">Base address for requests with a relative <see cref="HTTPClientRequest.BaseUri"/>.</param>
    public FakeHttpClientWrapper(SmartHttpClientOptions options, Uri? baseAddress = null)
        : this(new FakeHandler(), options, baseAddress)
    {
    }

    private FakeHttpClientWrapper(FakeHandler handler, SmartHttpClientOptions options, Uri? baseAddress)
        : base(new FakeFactory(handler, baseAddress), Options.Create(options))
    {
        _handler = handler;
    }

    /// <summary>
    /// Gets every request sent so far, in order.
    /// </summary>
    public IReadOnlyList<RecordedRequest> Requests => _handler.Recorded;

    /// <summary>
    /// Sets up a response for requests with this method and URL. The URL can be absolute
    /// ("https://api.example.com/people/1") or a path ("/people/1"). The query string is only compared when the URL
    /// includes one. When several setups match, the most recent wins.
    /// </summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="url">The URL or path.</param>
    /// <returns>The setup, to choose the response.</returns>
    public FakeResponseSetup When(HttpMethod method, string url)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentException.ThrowIfNullOrEmpty(url);

        return When(request => request.Method == method && UrlMatches(request.RequestUri, url));
    }

    /// <summary>
    /// Sets up a response for requests that match a condition.
    /// </summary>
    /// <param name="match">The condition.</param>
    /// <returns>The setup, to choose the response.</returns>
    public FakeResponseSetup When(Func<HttpRequestMessage, bool> match)
    {
        ArgumentNullException.ThrowIfNull(match);

        var setup = new FakeResponseSetup(match);
        _handler.Setups.Insert(0, setup);
        return setup;
    }

    /// <summary>
    /// Sets up a response for any request not matched by a more specific setup.
    /// </summary>
    /// <returns>The setup, to choose the response.</returns>
    public FakeResponseSetup WhenAny()
    {
        var setup = new FakeResponseSetup(_ => true);
        _handler.Setups.Add(setup);
        return setup;
    }

    private static bool UrlMatches(Uri? actual, string expected)
    {
        if (actual is null)
        {
            return false;
        }

        bool compareQuery = expected.Contains('?');

        if (expected.StartsWith('/'))
        {
            var path = compareQuery ? actual.PathAndQuery : actual.AbsolutePath;
            return string.Equals(path, expected, StringComparison.OrdinalIgnoreCase);
        }

        var expectedUri = new Uri(expected, UriKind.Absolute);
        var format = compareQuery ? UriComponents.HttpRequestUrl : UriComponents.SchemeAndServer | UriComponents.Path;

        return string.Equals(actual.GetComponents(format, UriFormat.Unescaped),
            expectedUri.GetComponents(format, UriFormat.Unescaped), StringComparison.OrdinalIgnoreCase);
    }

    // ----------------------------------------------------------------------------------------

    private sealed class FakeFactory(HttpMessageHandler handler, Uri? baseAddress) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { BaseAddress = baseAddress };
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly object _lock = new();
        private readonly List<RecordedRequest> _recorded = [];

        public List<FakeResponseSetup> Setups { get; } = [];

        public IReadOnlyList<RecordedRequest> Recorded
        {
            get
            {
                lock (_lock)
                {
                    return _recorded.ToList();
                }
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var headers = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Content is null ? request.Headers : request.Headers.Concat(request.Content.Headers))
            {
                headers[header.Key] = header.Value.ToList();
            }

            lock (_lock)
            {
                _recorded.Add(new RecordedRequest(request.Method, request.RequestUri!, headers, body));
            }

            var setup = Setups.FirstOrDefault(s => s.Matches(request))
                ?? throw new InvalidOperationException(
                    $"FakeHttpClientWrapper has no response set up for {request.Method} {request.RequestUri}. " +
                    "Add one with When(...) or WhenAny().");

            var response = await setup.CreateResponseAsync(request, cancellationToken).ConfigureAwait(false);
            response.RequestMessage ??= request;
            return response;
        }
    }
}

/// <summary>
/// A request captured by <see cref="FakeHttpClientWrapper"/>.
/// </summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Uri">The full URL, including the query string.</param>
/// <param name="Headers">The request and content headers (credentials are not hidden).</param>
/// <param name="Body">The body as text, or null if there was none.</param>
public sealed record RecordedRequest(
    HttpMethod Method,
    Uri Uri,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Headers,
    string? Body);

/// <summary>
/// Chooses the response for a <see cref="FakeHttpClientWrapper.When(HttpMethod, string)"/> setup.
/// </summary>
public sealed class FakeResponseSetup
{
    private readonly Func<HttpRequestMessage, bool> _match;
    private Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond =
        (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

    internal FakeResponseSetup(Func<HttpRequestMessage, bool> match) => _match = match;

    internal bool Matches(HttpRequestMessage request) => _match(request);

    internal Task<HttpResponseMessage> CreateResponseAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => _respond(request, cancellationToken);

    /// <summary>
    /// Responds with a status code and an optional body.
    /// </summary>
    /// <param name="statusCode">The status code.</param>
    /// <param name="body">The body text, or null for no body.</param>
    /// <param name="mediaType">The body's media type. Defaults to "text/plain".</param>
    public void Respond(HttpStatusCode statusCode, string? body = null, string mediaType = MediaTypeNames.Text.Plain)
    {
        _respond = (_, _) => Task.FromResult(new HttpResponseMessage(statusCode)
        {
            Content = body is null ? new ByteArrayContent([]) : new StringContent(body, Encoding.UTF8, mediaType)
        });
    }

    /// <summary>
    /// Responds with a value serialized as JSON.
    /// </summary>
    /// <param name="value">The value to serialize.</param>
    /// <param name="statusCode">The status code. Defaults to 200 OK.</param>
    /// <param name="options">JSON settings; the library default when null.</param>
    public void RespondJson(object value, HttpStatusCode statusCode = HttpStatusCode.OK, JsonSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(value);

        var resolved = options ?? ResponseReader.DefaultSerializerOptions;
        var json = JsonSerializer.Serialize(value, ResponseReader.GetTypeInfo(resolved, value.GetType()));
        Respond(statusCode, json, MediaTypeNames.Application.Json);
    }

    /// <summary>
    /// Responds with a file download (a body with a Content-Disposition header).
    /// </summary>
    /// <param name="content">The file contents.</param>
    /// <param name="fileName">The file name.</param>
    /// <param name="mediaType">The file's media type; guessed from the file name when null.</param>
    public void RespondFile(byte[] content, string fileName, string? mediaType = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrEmpty(fileName);

        _respond = (_, _) =>
        {
            var body = new ByteArrayContent(content);
            body.Headers.ContentType = new MediaTypeHeaderValue(mediaType ?? MediaTypes.FromFileName(fileName));
            body.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = fileName };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = body });
        };
    }

    /// <summary>
    /// Responds with a response built from the request, e.g. to vary it by attempt or echo the body.
    /// </summary>
    /// <param name="respond">Builds the response.</param>
    public void RespondWith(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        ArgumentNullException.ThrowIfNull(respond);
        _respond = (request, _) => Task.FromResult(respond(request));
    }

    /// <summary>
    /// Throws instead of responding, e.g. <c>new HttpRequestException("No such host")</c> to simulate a network failure.
    /// </summary>
    /// <param name="exception">The exception to throw.</param>
    public void Throw(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        _respond = (_, _) => Task.FromException<HttpResponseMessage>(exception);
    }

    /// <summary>
    /// Never responds, so the request times out (or is cancelled). Use with a short <see cref="HTTPClientRequest.Timeout"/>.
    /// </summary>
    public void TimeOut()
    {
        _respond = async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("Unreachable");
        };
    }
}
