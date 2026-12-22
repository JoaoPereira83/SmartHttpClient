using SmartHttpClient.Models;

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net.Mime;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;

namespace SmartHttpClient.Internal;

/// <summary>
/// Response parsing shared by <see cref="HTTPClientWrapper"/> and the default interface implementations.
/// </summary>
internal static class ResponseReader
{
    /// <summary>
    /// The library's default serializer options, used when neither <see cref="SmartHttpClientOptions.JsonSerializerOptions"/>
    /// nor <see cref="HTTPClientRequest.JsonSerializerOptions"/> is set. Shared, because creating options per call
    /// defeats System.Text.Json's metadata cache.
    /// </summary>
    internal static readonly JsonSerializerOptions DefaultSerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Regular expression to remove leading and trailing non-alphanumeric characters (optional underscores).
    /// </summary>
    private static readonly Regex _fileNameTrim = new(@"^[\W_]+|[\W_]+$", RegexOptions.Compiled);

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Checks whether a media type is JSON: "application/json" or any "+json" type such as
    /// "application/problem+json".
    /// </summary>
    internal static bool IsJsonMediaType(string? mediaType)
    {
        return mediaType is not null
            && (mediaType.Equals(MediaTypeNames.Application.Json, StringComparison.OrdinalIgnoreCase)
                || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase));
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Builds a readable error message for a non-success response body.
    /// </summary>
    internal static string BuildErrorMessage(HttpResponseMessage response, string responseContent)
    {
        string? mediaType = response.Content.Headers.ContentType?.MediaType;

        if (IsJsonMediaType(mediaType))
        {
            return ParseErrorMessage(responseContent);
        }

        if (mediaType == MediaTypeNames.Text.Plain)
        {
            return responseContent;
        }

        return $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}: {responseContent}";
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Deserializes JSON content. Returns default for an empty body.
    /// </summary>
    internal static async Task<T> DeserializeJsonContentAsync<T>(HttpContent content, JsonSerializerOptions options, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength == 0)
        {
            return default!;
        }

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

        if (stream.CanSeek && stream.Length == 0)
        {
            return default!;
        }

        return await JsonSerializer.DeserializeAsync(stream, GetTypeInfo<T>(options), cancellationToken).ConfigureAwait(false) ?? default!;
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Gets the JSON metadata for <typeparamref name="T"/>. Unlike the JsonSerializer overloads that take options,
    /// this is safe for trimming and Native AOT: with a source-generated JsonSerializerContext as the options'
    /// TypeInfoResolver no reflection is used, and without one System.Text.Json falls back to reflection when the app
    /// allows it.
    /// </summary>
    internal static JsonTypeInfo<T> GetTypeInfo<T>(JsonSerializerOptions options)
        => (JsonTypeInfo<T>)GetTypeInfo(options, typeof(T));

    private static readonly object _resolverLock = new();

    /// <summary>
    /// Gets the JSON metadata for a runtime type. See <see cref="GetTypeInfo{T}(JsonSerializerOptions)"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The app has turned off reflection-based JSON (e.g. Native AOT)
    /// and no source-generated resolver was configured.</exception>
    [UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode",
        Justification = "Mirrors JsonSerializer: reflection is used only when the caller configured no TypeInfoResolver " +
                        "and the app allows reflection-based JSON. Native AOT apps turn that off, and then get the " +
                        "InvalidOperationException below telling them to configure a source-generated JsonSerializerContext.")]
    [UnconditionalSuppressMessage("AOT", "IL3050:RequiresDynamicCode",
        Justification = "See the IL2026 justification: only reached when the app allows reflection-based JSON.")]
    internal static JsonTypeInfo GetTypeInfo(JsonSerializerOptions options, Type type)
    {
        // Options created with "new JsonSerializerOptions()" have no resolver until first used. The JsonSerializer
        // overloads that take options fill in the reflection resolver themselves; GetTypeInfo does not, so do the same.
        // Several requests can share one options object, so set the resolver once, under a lock: setting it after
        // another thread has started using (and so locked) the options would throw.
        if (options.TypeInfoResolver is null && !options.IsReadOnly)
        {
            lock (_resolverLock)
            {
                if (options.TypeInfoResolver is null && !options.IsReadOnly)
                {
                    if (!JsonSerializer.IsReflectionEnabledByDefault)
                    {
                        throw new InvalidOperationException(
                            "Reflection-based JSON is turned off in this app (as in Native AOT), so SmartHttpClient needs " +
                            "source-generated JSON metadata. Set SmartHttpClientOptions.JsonSerializerOptions (or " +
                            "HTTPClientRequest.JsonSerializerOptions) to new JsonSerializerOptions { TypeInfoResolver = " +
                            "YourJsonContext.Default }, where YourJsonContext is a JsonSerializerContext with a " +
                            "[JsonSerializable] attribute for each type you send or receive.");
                    }

                    options.TypeInfoResolver = new DefaultJsonTypeInfoResolver();
                }
            }
        }

        return options.GetTypeInfo(type);
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Reads a file response from content that has a Content-Disposition header.
    /// </summary>
    internal static async Task<FileResponse> GetFileResponseAsync(HttpContent content, CancellationToken cancellationToken)
    {
        var disposition = content.Headers.ContentDisposition!;
        var fileName = TrimQuotes(disposition.FileName ?? disposition.FileNameStar ?? string.Empty);
        var responseBytes = await content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

        return new FileResponse { FileName = fileName, FileContent = responseBytes };
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Reads a response into an <see cref="HttpResult{T}"/>. Never throws for status codes or for bodies
    /// that cannot be deserialized.
    /// </summary>
    /// <param name="response">The response to read.</param>
    /// <param name="request">The request that was sent, used to hide API keys in the result. May be null.</param>
    /// <param name="options">The serializer options to read the body with.</param>
    /// <param name="stopwatch">A stopwatch started before the request was sent.</param>
    /// <param name="cancellationToken">A token to cancel reading the body.</param>
    internal static async Task<HttpResult<T>> BuildResultAsync<T>(
        HttpResponseMessage response,
        HTTPClientRequest? request,
        JsonSerializerOptions options,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        var content = response.Content;
        var mediaType = content.Headers.ContentType?.MediaType;
        var sent = response.RequestMessage;
        var apiKeyHeader = request?.Authenticator?.ApiKeyHeaderName;
        var apiKeyQuery = request?.Authenticator?.ApiKeyQueryParameterName;

        T? data = default;
        ResponseBody? body = null;
        string? errorMessage = null;
        string? deserializationError = null;
        long? contentLength;

        // File downloads: the body is binary, so it is not exposed as text.
        if (response.IsSuccessStatusCode && content.Headers.ContentDisposition is not null && typeof(T) == typeof(FileResponse))
        {
            var file = await GetFileResponseAsync(content, cancellationToken).ConfigureAwait(false);
            data = (T)(object)file;
            contentLength = file.FileContent.LongLength;
        }
        else
        {
            var bytes = await content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            contentLength = bytes.LongLength;
            body = new ResponseBody(bytes, GetEncoding(content));

            if (response.IsSuccessStatusCode)
            {
                (data, deserializationError) = ReadBody<T>(body, mediaType, options);
            }
            else
            {
                errorMessage = BuildErrorMessage(response, body.Text);
            }
        }

        stopwatch.Stop();

        return new HttpResult<T>
        {
            StatusCode = response.StatusCode,
            ReasonPhrase = response.ReasonPhrase,
            IsSuccessStatusCode = response.IsSuccessStatusCode,
            Data = data,
            Body = body,
            RetryAfter = RateLimits.RetryAfter(response),
            RateLimitRemaining = RateLimits.Remaining(response),
            RateLimitLimit = RateLimits.Limit(response),
            ContentType = mediaType,
            ContentLength = contentLength,
            Headers = CollectHeaders(response),
            RequestMethod = sent?.Method,
            RequestUri = RedactQuery(sent?.RequestUri, apiKeyQuery),
            RequestHeaders = CollectRequestHeaders(sent, apiKeyHeader),
            Elapsed = stopwatch.Elapsed,
            ErrorMessage = errorMessage,
            DeserializationError = deserializationError,
            SerializerOptions = options
        };
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Gets the body's text encoding from its charset, defaulting to UTF-8.
    /// </summary>
    private static Encoding GetEncoding(HttpContent content)
    {
        var charset = content.Headers.ContentType?.CharSet?.Trim('"');

        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                return Encoding.GetEncoding(charset);
            }
            catch (ArgumentException)
            {
                // Unknown charset: keep UTF-8.
            }
        }

        return Encoding.UTF8;
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Reads the body as <typeparamref name="T"/>. UTF-8 JSON (almost every API) is read straight from the bytes,
    /// without first turning the body into a string.
    /// </summary>
    private static (T? Data, string? Error) ReadBody<T>(ResponseBody body, string? mediaType, JsonSerializerOptions options)
    {
        // An empty body (e.g. 204 No Content) is not an error.
        if (body.IsEmptyOrWhiteSpace)
        {
            return (default, null);
        }

        // Asking for a string returns the body as-is, whatever the media type.
        if (typeof(T) == typeof(string))
        {
            return ((T)(object)body.Text, null);
        }

        // Try JSON when the server says it is JSON, or sends no media type and the body looks like JSON.
        bool treatAsJson = IsJsonMediaType(mediaType) || (mediaType is null && body.LooksLikeJson);

        if (!treatAsJson)
        {
            return (default, $"Expected a JSON body to read as {typeof(T).Name}, but the server returned '{mediaType ?? "no content type"}'.");
        }

        try
        {
            var data = body.Deserialize(GetTypeInfo<T>(options));

            return data is null
                ? (default, $"The JSON body was null and could not be read as {typeof(T).Name}.")
                : (data, null);
        }
        catch (JsonException ex)
        {
            return (default, $"The JSON body could not be read as {typeof(T).Name}: {ex.Message}");
        }
    }


    // ----------------------------------------------------------------------------------------

    private static Dictionary<string, IReadOnlyList<string>> CollectHeaders(HttpResponseMessage response)
    {
        var headers = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var header in response.Headers.Concat(response.Content.Headers))
        {
            headers[header.Key] = header.Value.ToList();
        }

        return headers;
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Headers whose values are secrets and are hidden in <see cref="HttpResult{T}.RequestHeaders"/>.
    /// </summary>
    private static readonly HashSet<string> _secretHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization",
        "Proxy-Authorization"
    };

    private static Dictionary<string, IReadOnlyList<string>> CollectRequestHeaders(HttpRequestMessage? request, string? apiKeyHeaderName)
    {
        var headers = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

        if (request is null)
        {
            return headers;
        }

        IEnumerable<KeyValuePair<string, IEnumerable<string>>> all = request.Headers;

        if (request.Content is not null)
        {
            all = all.Concat(request.Content.Headers);
        }

        foreach (var header in all)
        {
            if (_secretHeaders.Contains(header.Key))
            {
                headers[header.Key] = header.Value.Select(Redact).ToList();
            }
            else if (apiKeyHeaderName is not null && header.Key.Equals(apiKeyHeaderName, StringComparison.OrdinalIgnoreCase))
            {
                headers[header.Key] = header.Value.Select(_ => "***").ToList();
            }
            else
            {
                headers[header.Key] = header.Value.ToList();
            }
        }

        return headers;
    }

    /// <summary>
    /// Replaces the value of the API key query parameter with "***".
    /// </summary>
    private static Uri? RedactQuery(Uri? uri, string? parameterName)
    {
        if (uri is null || string.IsNullOrEmpty(parameterName) || string.IsNullOrEmpty(uri.Query))
        {
            return uri;
        }

        var encodedName = Regex.Escape(UrlEncoder.Default.Encode(parameterName));
        var redacted = Regex.Replace(uri.AbsoluteUri, $@"(?<=[?&]{encodedName}=)[^&#]*", "***");

        return new Uri(redacted);
    }

    /// <summary>
    /// Keeps the scheme of a credential ("Bearer abc" becomes "Bearer ***").
    /// </summary>
    private static string Redact(string value)
    {
        var space = value.IndexOf(' ');
        return space > 0 ? value[..space] + " ***" : "***";
    }

    // ----------------------------------------------------------------------------------------

    private static string TrimQuotes(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return fileName;
        }

        return _fileNameTrim.Replace(fileName, "");
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Extracts a readable error message from a JSON error response by collecting all leaf values.
    /// Falls back to the raw content when the JSON cannot be parsed.
    /// </summary>
    private static string ParseErrorMessage(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return "Empty error response.";
        }

        try
        {
            using var jsonDocument = JsonDocument.Parse(content);
            var messages = new List<string>();
            ExtractLeafValues(jsonDocument.RootElement, messages);
            return messages.Count > 0 ? string.Join(Environment.NewLine, messages) : content;
        }
        catch (JsonException)
        {
            return content;
        }
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Recursively collects the string, number and boolean values of a JSON element.
    /// </summary>
    private static void ExtractLeafValues(JsonElement element, IList<string> output)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    ExtractLeafValues(property.Value, output);
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    ExtractLeafValues(item, output);
                }
                break;

            case JsonValueKind.String:
                var text = element.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    output.Add(text);
                }
                break;

            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
                output.Add(element.ToString());
                break;
        }
    }
}
