using SmartHttpClient.Models;

using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace SmartHttpClient.Internal;

/// <summary>
/// Reads streamed responses: Server-Sent Events, and JSON lists (arrays or newline-delimited JSON).
/// </summary>
internal static class StreamReaders
{
    // ----------------------------------------------------------------------------------------

    internal static async IAsyncEnumerable<ServerSentEvent<T>> ReadEventsAsync<T>(
        Func<CancellationToken, Task<HttpStreamResult>> send,
        JsonSerializerOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var response = await send(cancellationToken).ConfigureAwait(false);
        await response.EnsureSuccessAsync(cancellationToken).ConfigureAwait(false);

        var parser = SseParser.Create(response.Content, (eventType, data) => ParseEvent<T>(eventType, data, options));

        await foreach (var item in parser.EnumerateAsync(cancellationToken).ConfigureAwait(false))
        {
            var sse = item.Data;

            // OpenAI-style APIs end the stream with a "[DONE]" event that is not JSON.
            if (sse.RawData.AsSpan().Trim().SequenceEqual("[DONE]"))
            {
                yield break;
            }

            yield return item.EventId is null
                ? sse
                : new ServerSentEvent<T>(sse.EventType, item.EventId, sse.Data, sse.RawData, sse.DeserializationError, options);
        }
    }

    private static ServerSentEvent<T> ParseEvent<T>(string eventType, ReadOnlySpan<byte> data, JsonSerializerOptions options)
    {
        var raw = Encoding.UTF8.GetString(data);

        if (typeof(T) == typeof(string))
        {
            return new ServerSentEvent<T>(eventType, null, (T)(object)raw, raw, null, options);
        }

        var trimmed = raw.AsSpan().Trim();

        if (trimmed.IsEmpty || trimmed.SequenceEqual("[DONE]"))
        {
            return new ServerSentEvent<T>(eventType, null, default, raw, null, options);
        }

        try
        {
            var value = JsonSerializer.Deserialize(data, ResponseReader.GetTypeInfo<T>(options));
            return new ServerSentEvent<T>(eventType, null, value, raw, null, options);
        }
        catch (JsonException ex)
        {
            return new ServerSentEvent<T>(eventType, null, default, raw,
                $"The event data could not be read as {typeof(T).Name}: {ex.Message}", options);
        }
    }

    // ----------------------------------------------------------------------------------------

    private static readonly string[] _lineDelimitedMediaTypes =
    [
        "application/x-ndjson",
        "application/ndjson",
        "application/jsonl",
        "application/x-jsonlines",
        "application/jsonlines",
        "application/json-seq"
    ];

    internal static async IAsyncEnumerable<T> ReadItemsAsync<T>(
        Func<CancellationToken, Task<HttpStreamResult>> send,
        JsonSerializerOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var response = await send(cancellationToken).ConfigureAwait(false);
        await response.EnsureSuccessAsync(cancellationToken).ConfigureAwait(false);

        var typeInfo = ResponseReader.GetTypeInfo<T>(options);
        var mediaType = response.ContentType;
        bool lineDelimited = mediaType is not null
            && _lineDelimitedMediaTypes.Contains(mediaType, StringComparer.OrdinalIgnoreCase);

        // Without a line-delimited media type, look at the first character: '[' is an array, anything else is
        // treated as one JSON value per line.
        var (first, stream) = await PeekFirstNonWhiteSpaceAsync(response.Content, cancellationToken).ConfigureAwait(false);

        await using (stream.ConfigureAwait(false))
        {
            if (first < 0)
            {
                yield break;
            }

            if (!lineDelimited && first == '[')
            {
                await foreach (var item in JsonSerializer.DeserializeAsyncEnumerable(stream, typeInfo, cancellationToken).ConfigureAwait(false))
                {
                    yield return item!;
                }

                yield break;
            }

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 16 * 1024, leaveOpen: true);

            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                // json-seq (RFC 7464) starts each record with a record separator character.
                var json = line.Trim().TrimStart('\u001e');

                if (json.Length > 0)
                {
                    yield return JsonSerializer.Deserialize(json, typeInfo)!;
                }
            }
        }
    }

    /// <summary>
    /// Reads until the first non-whitespace byte and returns it with a stream that still starts from the beginning.
    /// Returns -1 for an empty body.
    /// </summary>
    private static async Task<(int First, Stream Stream)> PeekFirstNonWhiteSpaceAsync(Stream source, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        var count = 0;

        while (true)
        {
            if (count == buffer.Length)
            {
                Array.Resize(ref buffer, buffer.Length * 2);
            }

            var read = await source.ReadAsync(buffer.AsMemory(count), cancellationToken).ConfigureAwait(false);

            if (read == 0)
            {
                return (-1, new PrefixedStream(buffer, count, source));
            }

            for (var i = count; i < count + read; i++)
            {
                // Skip whitespace and a UTF-8 byte order mark.
                if (buffer[i] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0xEF or 0xBB or 0xBF))
                {
                    var first = buffer[i];
                    return (first, new PrefixedStream(buffer, count + read, source));
                }
            }

            count += read;
        }
    }

    /// <summary>
    /// A read-only stream that returns some already-read bytes, then the rest of the source stream.
    /// </summary>
    private sealed class PrefixedStream(byte[] prefix, int prefixLength, Stream source) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_position < prefixLength)
            {
                var n = Math.Min(buffer.Length, prefixLength - _position);
                prefix.AsSpan(_position, n).CopyTo(buffer);
                _position += n;
                return n;
            }

            return source.Read(buffer);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position < prefixLength)
            {
                var n = Math.Min(buffer.Length, prefixLength - _position);
                prefix.AsMemory(_position, n).CopyTo(buffer);
                _position += n;
                return ValueTask.FromResult(n);
            }

            return source.ReadAsync(buffer, cancellationToken);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        // The source stream belongs to the HttpStreamResult, which disposes it.
    }
}
