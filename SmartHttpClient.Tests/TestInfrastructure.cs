using System.Net;
using System.Text;

namespace SmartHttpClient.Tests;

/// <summary>
/// A message handler that records each request and returns a canned response.
/// </summary>
internal sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    /// <summary>Request bodies, captured before the wrapper disposes the request.</summary>
    public List<string?> Bodies { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
        return await respond(request, cancellationToken);
    }

    public static StubHandler Returning(HttpStatusCode status, string? body = null, string mediaType = "application/json")
        => new((_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = body is null ? new ByteArrayContent([]) : new StringContent(body, Encoding.UTF8, mediaType)
        }));
}

/// <summary>
/// An IHttpClientFactory that hands out clients backed by a single stub handler.
/// </summary>
internal sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

internal static class Requests
{
    public static readonly Uri Url = new("https://api.example.com/items");

    public static HTTPClientWrapper Wrapper(StubHandler handler) => new(new StubFactory(handler));

    public static HTTPClientRequest Get(IDictionary<string, string>? headers = null) => new()
    {
        BaseUri = Url,
        Method = HttpMethod.Get,
        Headers = headers
    };
}

public sealed class Item
{
    public int Id { get; set; }
    public string? Name { get; set; }
}
