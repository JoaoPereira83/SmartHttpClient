using SmartHttpClient.Enum;
using SmartHttpClient.Helpers;
using SmartHttpClient.Internal;

using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Net.Mime;
using System.Text;
using System.Text.Json;

namespace SmartHttpClient;

/// <summary>
/// Builds request bodies other than JSON, like Postman's "x-www-form-urlencoded", "form-data" and "raw" tabs.
/// Assign the result to <see cref="HTTPClientRequest.HttpContent"/>.
/// </summary>
/// <example>
/// <code>
/// var request = new HTTPClientRequest
/// {
///     BaseUri = new Uri("https://api.example.com/upload"),
///     Method = HttpMethod.Post,
///     HttpContent = HttpContentFactory.Multipart()
///         .AddField("title", "Invoice")
///         .AddFile("file", @"C:\invoices\march.pdf")
///         .Build()
/// };
/// </code>
/// </example>
public static class HttpContentFactory
{
    /// <summary>
    /// Creates an "application/x-www-form-urlencoded" body from name/value pairs.
    /// </summary>
    /// <param name="fields">The form fields.</param>
    /// <returns>The form body.</returns>
    public static FormUrlEncodedContent FormUrlEncoded(IEnumerable<KeyValuePair<string, string>> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return new FormUrlEncodedContent(fields);
    }

    /// <summary>
    /// Creates an "application/x-www-form-urlencoded" body from an object's properties (camelCase names) or a dictionary.
    /// Values are formatted the same on every machine (see <see cref="QueryStringFormat.Invariant"/>); null and empty
    /// values are left out.
    /// </summary>
    /// <param name="fields">An object or dictionary.</param>
    /// <returns>The form body.</returns>
    [RequiresUnreferencedCode(StringQuery.ReflectionMessage)]
    public static FormUrlEncodedContent FormUrlEncoded(object fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return new FormUrlEncodedContent(StringQuery.QueryParams(fields, QueryStringFormat.Invariant));
    }

    /// <summary>
    /// Starts a "multipart/form-data" body, used to upload files together with other fields.
    /// </summary>
    /// <returns>A builder; call <see cref="MultipartFormBuilder.Build"/> when done.</returns>
    public static MultipartFormBuilder Multipart() => new();

    /// <summary>
    /// Creates a text body with the given media type, e.g. XML or CSV.
    /// </summary>
    /// <param name="text">The body text.</param>
    /// <param name="mediaType">The media type, e.g. "application/xml". Defaults to "text/plain".</param>
    /// <returns>The text body, encoded as UTF-8.</returns>
    public static StringContent Text(string text, string mediaType = MediaTypeNames.Text.Plain)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new StringContent(text, Encoding.UTF8, mediaType);
    }

    /// <summary>
    /// Creates a binary body, like Postman's "binary" tab.
    /// </summary>
    /// <param name="bytes">The body bytes.</param>
    /// <param name="mediaType">The media type. Defaults to "application/octet-stream".</param>
    /// <returns>The binary body.</returns>
    public static ByteArrayContent Binary(byte[] bytes, string mediaType = MediaTypeNames.Application.Octet)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return content;
    }
}

/// <summary>
/// Builds a "multipart/form-data" body. Create one with <see cref="HttpContentFactory.Multipart"/>.
/// </summary>
public sealed class MultipartFormBuilder
{
    private readonly MultipartFormDataContent _content = new();

    internal MultipartFormBuilder()
    {
    }

    /// <summary>
    /// Adds a text field.
    /// </summary>
    /// <param name="name">The field name.</param>
    /// <param name="value">The field value.</param>
    /// <returns>This builder, for chaining.</returns>
    public MultipartFormBuilder AddField(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);

        _content.Add(new StringContent(value, Encoding.UTF8), name);
        return this;
    }

    /// <summary>
    /// Adds a field containing a value serialized as JSON.
    /// </summary>
    /// <param name="name">The field name.</param>
    /// <param name="value">The value to serialize.</param>
    /// <param name="options">JSON settings; the library default when null.</param>
    /// <returns>This builder, for chaining.</returns>
    public MultipartFormBuilder AddJson(string name, object value, JsonSerializerOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);

        var resolved = options ?? ResponseReader.DefaultSerializerOptions;
        var json = JsonSerializer.Serialize(value, ResponseReader.GetTypeInfo(resolved, value.GetType()));
        _content.Add(new StringContent(json, Encoding.UTF8, MediaTypeNames.Application.Json), name);
        return this;
    }

    /// <summary>
    /// Adds a file from disk. The file is read into memory now, so the request can be sent more than once and
    /// no file handle stays open. For very large files use <see cref="AddFile(string, Stream, string, string?)"/>.
    /// </summary>
    /// <param name="name">The field name the server expects, e.g. "file".</param>
    /// <param name="filePath">The path of the file.</param>
    /// <param name="contentType">The file's media type; guessed from the extension when null.</param>
    /// <returns>This builder, for chaining.</returns>
    public MultipartFormBuilder AddFile(string name, string filePath, string? contentType = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath);

        return AddFile(name, File.ReadAllBytes(filePath), Path.GetFileName(filePath), contentType);
    }

    /// <summary>
    /// Adds a file from memory.
    /// </summary>
    /// <param name="name">The field name the server expects, e.g. "file".</param>
    /// <param name="bytes">The file contents.</param>
    /// <param name="fileName">The file name sent to the server.</param>
    /// <param name="contentType">The file's media type; guessed from the file name when null.</param>
    /// <returns>This builder, for chaining.</returns>
    public MultipartFormBuilder AddFile(string name, byte[] bytes, string fileName, string? contentType = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        return AddFilePart(name, new ByteArrayContent(bytes), fileName, contentType);
    }

    /// <summary>
    /// Adds a file from a stream, without loading it into memory. The stream is read when the request is sent,
    /// so the request can only be sent once unless the stream is rewound. Dispose the built content (or the stream)
    /// when finished.
    /// </summary>
    /// <param name="name">The field name the server expects, e.g. "file".</param>
    /// <param name="stream">The file contents.</param>
    /// <param name="fileName">The file name sent to the server.</param>
    /// <param name="contentType">The file's media type; guessed from the file name when null.</param>
    /// <returns>This builder, for chaining.</returns>
    public MultipartFormBuilder AddFile(string name, Stream stream, string fileName, string? contentType = null)
    {
        ArgumentNullException.ThrowIfNull(stream);

        return AddFilePart(name, new StreamContent(stream), fileName, contentType);
    }

    /// <summary>
    /// Returns the finished body, ready for <see cref="HTTPClientRequest.HttpContent"/>.
    /// </summary>
    /// <returns>The multipart body.</returns>
    public MultipartFormDataContent Build() => _content;

    private MultipartFormBuilder AddFilePart(string name, HttpContent part, string fileName, string? contentType)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(fileName);

        part.Headers.ContentType = new MediaTypeHeaderValue(contentType ?? MediaTypes.FromFileName(fileName));
        _content.Add(part, name, fileName);
        return this;
    }
}
