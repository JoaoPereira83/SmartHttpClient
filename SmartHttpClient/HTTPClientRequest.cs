using SmartHttpClient.Enum;
using SmartHttpClient.Models;

using System.Text.Json;

namespace SmartHttpClient;

/// <summary>
/// Represents an HTTP client request.
/// </summary>
public class HTTPClientRequest
{
    /// <summary>
    /// Gets or sets the URI of the request. It can be absolute ("https://api.example.com/users/{id}") or, with a named
    /// client that has a base address (see <see cref="ClientName"/>), relative ("users/{id}"). "{name}" placeholders are
    /// filled from <see cref="PathParameters"/>.
    /// </summary>
    public required Uri BaseUri { get; init; }

    /// <summary>
    /// Gets or sets the HTTP method of the request.
    /// </summary>
    public required HttpMethod Method { get; init; }

    /// <summary>
    /// Gets or sets the headers of the request.
    /// </summary>
    public IDictionary<string, string>? Headers { get; init; }

    /// <summary>
    /// Gets or sets the authenticator for the request.
    /// </summary>
    public Authenticator? Authenticator { get; init; }

    /// <summary>
    /// Gets or sets the HTTP content of the request. Takes precedence over <see cref="RequestBody"/>.
    /// </summary>
    /// <remarks>The content is not disposed after sending, so the same request can be sent more than once.
    /// Buffered content such as <see cref="StringContent"/> or <see cref="ByteArrayContent"/> can be re-sent as-is;
    /// a <see cref="StreamContent"/> can only be sent once unless its stream is rewound. Dispose the content
    /// yourself when you have finished with it.</remarks>
    public HttpContent? HttpContent { get; init; }

    /// <summary>
    /// Gets or sets the timeout of the request.
    /// </summary>
    public TimeSpan Timeout { get; init; } = default!;

    /// <summary>
    /// Gets or sets the request body of the request.
    /// </summary>
    public object? RequestBody { get; init; }

    /// <summary>
    /// Gets or sets the endpoint parameters of the request, added to the URL as a query string.
    /// Accepts an object (its properties become camelCase parameters) or a dictionary (its keys are used as-is).
    /// Null and empty values are left out.
    /// </summary>
    /// <remarks>Objects are read with reflection. In trimmed or Native AOT apps (e.g. Blazor WebAssembly) pass a
    /// dictionary, which is read without reflection.</remarks>
    public object? EndpointParams { get; init; }

    /// <summary>
    /// Gets or sets how <see cref="EndpointParams"/> values are formatted. Defaults to
    /// <see cref="QueryStringFormat.CurrentCulture"/> for compatibility; <see cref="QueryStringFormat.Invariant"/>
    /// gives the same URL on every machine and is recommended for new code.
    /// </summary>
    public QueryStringFormat QueryStringFormat { get; init; } = QueryStringFormat.CurrentCulture;

    /// <summary>
    /// Gets or sets the JSON settings for this request only: used to write <see cref="RequestBody"/> and to read
    /// the response. Overrides <see cref="SmartHttpClientOptions.JsonSerializerOptions"/>. When neither is set, the
    /// library default is used (PascalCase property names, case-insensitive reading, nulls not written).
    /// </summary>
    /// <example><c>JsonSerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)</c> sends camelCase JSON.</example>
    public JsonSerializerOptions? JsonSerializerOptions { get; init; }

    /// <summary>
    /// Gets or sets values for "{name}" placeholders in <see cref="BaseUri"/>, like Postman's path variables.
    /// Accepts an object (property names, case-insensitive) or a dictionary. Values are URL-escaped and formatted the
    /// same on every machine. When null, the URL is used as-is.
    /// </summary>
    /// <example>
    /// <code>
    /// BaseUri = new Uri("https://api.example.com/users/{id}/orders/{orderId}"),
    /// PathParameters = new { Id = 42, OrderId = "A-7" }      // https://api.example.com/users/42/orders/A-7
    /// </code>
    /// </example>
    /// <remarks>Objects are read with reflection; in trimmed or Native AOT apps pass a dictionary.</remarks>
    public object? PathParameters { get; init; }

    /// <summary>
    /// Gets or sets the name of the <see cref="IHttpClientFactory"/> client to send this request with, as registered with
    /// <see cref="SmartHttpClientServiceRegistration.AddSmartHttpClient(Microsoft.Extensions.DependencyInjection.IServiceCollection, string, Action{HttpClient})"/>
    /// or <c>services.AddHttpClient(name, ...)</c>. The named client's base address, default headers and handlers (such as
    /// retries) are used. When null, <see cref="SmartHttpClientOptions.DefaultClientName"/> is used, then the default client.
    /// </summary>
    public string? ClientName { get; init; }
}
