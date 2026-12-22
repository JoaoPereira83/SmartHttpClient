using SmartHttpClient.Internal;

using System.Text.Json;

namespace SmartHttpClient.Models;

/// <summary>
/// One Server-Sent Event, as returned by
/// <see cref="IHTTPClientWrapper.SendForEventsAsync{T}(HTTPClientRequest, CancellationToken)"/>.
/// </summary>
/// <typeparam name="T">The type the event's data is read as.</typeparam>
public sealed class ServerSentEvent<T>
{
    private readonly JsonSerializerOptions _options;

    internal ServerSentEvent(string eventType, string? id, T? data, string rawData, string? deserializationError, JsonSerializerOptions options)
    {
        EventType = eventType;
        Id = id;
        Data = data;
        RawData = rawData;
        DeserializationError = deserializationError;
        _options = options;
    }

    /// <summary>
    /// Gets the event type from the "event:" field, or "message" when the server did not send one. Services such as
    /// Anthropic Claude use it to say what the data contains (e.g. "content_block_delta" or "message_stop").
    /// </summary>
    public string EventType { get; }

    /// <summary>
    /// Gets the event ID from the "id:" field, or null when the server did not send one.
    /// </summary>
    public string? Id { get; }

    /// <summary>
    /// Gets the event's data read as <typeparamref name="T"/>, or default when the data is empty or could not be read
    /// (see <see cref="DeserializationError"/>).
    /// </summary>
    public T? Data { get; }

    /// <summary>
    /// Gets the event's data exactly as received. Multi-line data is joined with "\n".
    /// </summary>
    public string RawData { get; }

    /// <summary>
    /// Gets why the data could not be read as <typeparamref name="T"/>, or null when it was read (or was empty).
    /// </summary>
    public string? DeserializationError { get; }

    /// <summary>
    /// Reads the data as a different type, e.g. when each <see cref="EventType"/> carries a different shape.
    /// </summary>
    /// <typeparam name="TOther">The type to read the data as.</typeparam>
    /// <param name="value">The data, when it could be read.</param>
    /// <returns>True when the data was JSON that could be read as <typeparamref name="TOther"/>.</returns>
    public bool TryReadDataAs<TOther>(out TOther? value)
    {
        value = default;

        if (string.IsNullOrWhiteSpace(RawData))
        {
            return false;
        }

        try
        {
            value = JsonSerializer.Deserialize(RawData, ResponseReader.GetTypeInfo<TOther>(_options));
            return value is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public override string ToString() => $"{EventType}: {RawData}";
}
