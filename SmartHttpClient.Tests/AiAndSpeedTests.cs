using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

using Microsoft.Extensions.Options;

using SmartHttpClient.Models;
using SmartHttpClient.Testing;
using SmartHttpClient.Utility;

namespace SmartHttpClient.Tests;

/// <summary>
/// A response body the test writes to piece by piece, to prove data reaches the caller as it arrives.
/// </summary>
internal sealed class ChannelStream : Stream
{
    private readonly Channel<byte[]> _channel = Channel.CreateUnbounded<byte[]>();
    private byte[]? _current;
    private int _position;

    public bool IsDisposed { get; private set; }

    public void Send(string text) => _channel.Writer.TryWrite(Encoding.UTF8.GetBytes(text));

    public void End() => _channel.Writer.TryComplete();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (_current is null || _position == _current.Length)
        {
            if (!await _channel.Reader.WaitToReadAsync(cancellationToken))
            {
                return 0;
            }

            _channel.Reader.TryRead(out _current);
            _position = 0;
        }

        var n = Math.Min(buffer.Length, _current.Length - _position);
        _current.AsMemory(_position, n).CopyTo(buffer);
        _position += n;
        return n;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

    protected override void Dispose(bool disposing)
    {
        IsDisposed = true;
        _channel.Writer.TryComplete();
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal static class Streams
{
    public static (HTTPClientWrapper Http, StubHandler Handler) Returning(Stream body, string? mediaType)
    {
        var handler = new StubHandler((_, _) =>
        {
            var content = new StreamContent(body);
            if (mediaType is not null)
            {
                content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        return (Requests.Wrapper(handler), handler);
    }

    public static (HTTPClientWrapper Http, StubHandler Handler) Returning(string body, string? mediaType)
        => Returning(new MemoryStream(Encoding.UTF8.GetBytes(body)), mediaType);

    public static async Task<List<T>> ToListAsync<T>(IAsyncEnumerable<T> items)
    {
        var list = new List<T>();
        await foreach (var item in items)
        {
            list.Add(item);
        }
        return list;
    }

    /// <summary>Waits for the next item, failing the test instead of hanging if it never comes.</summary>
    public static async Task<T> NextAsync<T>(IAsyncEnumerator<T> enumerator)
    {
        Assert.True(await enumerator.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        return enumerator.Current;
    }
}

public sealed class ChatChunk
{
    public string? Text { get; set; }
}

public sealed class Delta
{
    public string? Type { get; set; }
    public DeltaText? Delta_ { get; set; }
}

public sealed class DeltaText
{
    public string? Text { get; set; }
}

public class ServerSentEventTests
{
    [Fact]
    public async Task OpenAI_style_stream_is_read_and_stops_at_DONE()
    {
        var body = "data: {\"text\":\"Hel\"}\n\ndata: {\"text\":\"lo\"}\n\ndata: [DONE]\n\ndata: {\"text\":\"never\"}\n\n";
        var (http, handler) = Streams.Returning(body, "text/event-stream");

        var events = await Streams.ToListAsync(http.SendForEventsAsync<ChatChunk>(new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Post,
            RequestBody = new { prompt = "Hi" }
        }));

        Assert.Equal(["Hel", "lo"], events.Select(e => e.Data!.Text));
        Assert.All(events, e => Assert.Equal("message", e.EventType));
        Assert.Equal("text/event-stream", handler.Requests.Single().Headers.Accept.Single().MediaType);
        Assert.Equal("""{"prompt":"Hi"}""", handler.Bodies.Single());
    }

    [Fact]
    public async Task Anthropic_style_event_types_ids_and_different_shapes()
    {
        var body = """
            event: message_start
            id: 1
            data: {"type":"message_start"}

            event: content_block_delta
            id: 2
            data: {"type":"content_block_delta","delta":{"text":"Hi"}}

            : a comment line, ignored

            event: message_stop
            data: {"type":"message_stop"}


            """.Replace("\r\n", "\n");
        var (http, _) = Streams.Returning(body, "text/event-stream");

        var events = await Streams.ToListAsync(http.SendForEventsAsync<JsonElement>(Requests.Get()));

        Assert.Equal(["message_start", "content_block_delta", "message_stop"], events.Select(e => e.EventType));
        Assert.Equal(["1", "2", null], events.Select(e => e.Id)); // each event's own id: field
        Assert.Equal("Hi", events[1].Data.GetProperty("delta").GetProperty("text").GetString());
        Assert.True(events[1].TryReadDataAs<Dictionary<string, JsonElement>>(out var asDictionary));
        Assert.Equal("content_block_delta", asDictionary!["type"].GetString());
    }

    [Fact]
    public async Task String_events_and_multi_line_data_are_returned_as_is()
    {
        var (http, _) = Streams.Returning("data: line one\ndata: line two\n\ndata: plain\n\n", "text/event-stream");

        var events = await Streams.ToListAsync(http.SendForEventsAsync<string>(Requests.Get()));

        Assert.Equal(["line one\nline two", "plain"], events.Select(e => e.Data));
    }

    [Fact]
    public async Task An_unreadable_event_does_not_end_the_stream()
    {
        var (http, _) = Streams.Returning("data: not json\n\ndata: {\"text\":\"ok\"}\n\n", "text/event-stream");

        var events = await Streams.ToListAsync(http.SendForEventsAsync<ChatChunk>(Requests.Get()));

        Assert.Equal(2, events.Count);
        Assert.Null(events[0].Data);
        Assert.Equal("not json", events[0].RawData);
        Assert.NotNull(events[0].DeserializationError);
        Assert.Equal("ok", events[1].Data!.Text);
    }

    [Fact]
    public async Task Events_arrive_one_at_a_time_as_the_server_sends_them()
    {
        var stream = new ChannelStream();
        var (http, _) = Streams.Returning(stream, "text/event-stream");
        await using var events = http.SendForEventsAsync<ChatChunk>(Requests.Get()).GetAsyncEnumerator();

        stream.Send("data: {\"text\":\"first\"}\n\n");
        Assert.Equal("first", (await Streams.NextAsync(events)).Data!.Text);   // the server has not finished

        stream.Send("data: {\"text\":\"second\"}\n\n");
        Assert.Equal("second", (await Streams.NextAsync(events)).Data!.Text);

        stream.End();
        Assert.False(await events.MoveNextAsync());
    }

    [Fact]
    public async Task Stopping_early_closes_the_connection()
    {
        var stream = new ChannelStream();
        var (http, _) = Streams.Returning(stream, "text/event-stream");
        stream.Send("data: {\"text\":\"a\"}\n\n");

        await foreach (var _ in http.SendForEventsAsync<ChatChunk>(Requests.Get()))
        {
            break;
        }

        Assert.True(stream.IsDisposed);
    }

    [Fact]
    public async Task Error_status_throws_ApiException_with_the_message_and_RetryAfter()
    {
        var handler = new StubHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("""{"error":{"message":"Rate limit reached"}}""", Encoding.UTF8, "application/json")
            };
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(20));
            return Task.FromResult(response);
        });

        var ex = await Assert.ThrowsAsync<ApiException>(() => Streams.ToListAsync(Requests.Wrapper(handler).SendForEventsAsync<ChatChunk>(Requests.Get())));

        Assert.Equal(HttpStatusCode.TooManyRequests, ex.StatusCode);
        Assert.Equal("Rate limit reached", ex.Message);
        Assert.Equal(TimeSpan.FromSeconds(20), ex.RetryAfter);
    }

    [Fact]
    public async Task A_custom_Accept_header_is_kept()
    {
        var (http, handler) = Streams.Returning("data: x\n\n", "text/event-stream");

        await Streams.ToListAsync(http.SendForEventsAsync<string>(Requests.Get(new Dictionary<string, string> { ["Accept"] = "application/x-custom" })));

        Assert.Equal("application/x-custom", handler.Requests.Single().Headers.Accept.Single().MediaType);
    }

    private sealed class LegacyImplementation : IHTTPClientWrapper
    {
        public Task<T> SendAsync<T>(HTTPClientRequest request) => Task.FromResult(default(T)!);
        public Task SendAsync(HTTPClientRequest request) => Task.CompletedTask;
        public Task<HttpResponseMessage> SendAsyncRaw(HTTPClientRequest request)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("data: {\"text\":\"old\"}\n\n[{\"id\":1}]") });
    }

    [Fact]
    public async Task Old_interface_implementations_get_working_streaming_methods()
    {
        IHTTPClientWrapper legacy = new LegacyImplementation();

        var events = await Streams.ToListAsync(legacy.SendForEventsAsync<string>(Requests.Get()));

        Assert.Equal("{\"text\":\"old\"}", events.First().Data);
    }

    [Fact]
    public async Task Works_with_FakeHttpClientWrapper()
    {
        var http = new FakeHttpClientWrapper();
        http.When(HttpMethod.Post, "/chat").Respond(HttpStatusCode.OK, "data: {\"text\":\"Hi\"}\n\ndata: [DONE]\n\n", "text/event-stream");

        var events = await Streams.ToListAsync(http.SendForEventsAsync<ChatChunk>(new HTTPClientRequest
        {
            BaseUri = new Uri("https://ai.example.com/chat"),
            Method = HttpMethod.Post
        }));

        Assert.Equal("Hi", Assert.Single(events).Data!.Text);
    }
}

public class StreamingItemTests
{
    [Fact]
    public async Task Json_array_is_read_item_by_item()
    {
        var (http, _) = Streams.Returning("""[{"id":1},{"id":2},{"id":3}]""", "application/json");

        var items = await Streams.ToListAsync(http.SendForItemsAsync<Item>(Requests.Get()));

        Assert.Equal([1, 2, 3], items.Select(i => i.Id));
    }

    [Theory]
    [InlineData("application/x-ndjson")]
    [InlineData("application/jsonl")]
    [InlineData(null)]
    [InlineData("text/plain")]
    public async Task Newline_delimited_json_is_read_line_by_line(string? mediaType)
    {
        var (http, _) = Streams.Returning("{\"id\":1}\n\n{\"id\":2}\r\n  {\"id\":3}\n", mediaType);

        var items = await Streams.ToListAsync(http.SendForItemsAsync<Item>(Requests.Get()));

        Assert.Equal([1, 2, 3], items.Select(i => i.Id));
    }

    [Fact]
    public async Task Ndjson_items_arrive_as_the_server_sends_them()
    {
        var stream = new ChannelStream();
        var (http, _) = Streams.Returning(stream, "application/x-ndjson");
        await using var items = http.SendForItemsAsync<Item>(Requests.Get()).GetAsyncEnumerator();

        stream.Send("{\"id\":1}\n");
        Assert.Equal(1, (await Streams.NextAsync(items)).Id);

        stream.Send("{\"id\":2}\n");
        Assert.Equal(2, (await Streams.NextAsync(items)).Id);

        stream.End();
        Assert.False(await items.MoveNextAsync());
    }

    [Fact]
    public async Task Array_items_arrive_as_the_server_sends_them()
    {
        var stream = new ChannelStream();
        var (http, _) = Streams.Returning(stream, "application/json");
        await using var items = http.SendForItemsAsync<Item>(Requests.Get()).GetAsyncEnumerator();

        stream.Send("[{\"id\":1},");
        Assert.Equal(1, (await Streams.NextAsync(items)).Id);

        stream.Send("{\"id\":2}]");
        stream.End();
        Assert.Equal(2, (await Streams.NextAsync(items)).Id);
        Assert.False(await items.MoveNextAsync());
    }

    [Fact]
    public async Task Empty_body_gives_no_items()
    {
        var (http, _) = Streams.Returning("  \n", "application/x-ndjson");

        Assert.Empty(await Streams.ToListAsync(http.SendForItemsAsync<Item>(Requests.Get())));
    }

    [Fact]
    public async Task A_bad_item_throws_JsonException()
    {
        var (http, _) = Streams.Returning("{\"id\":1}\n{oops\n", "application/x-ndjson");

        await Assert.ThrowsAnyAsync<JsonException>(() => Streams.ToListAsync(http.SendForItemsAsync<Item>(Requests.Get())));
    }

    [Fact]
    public async Task Error_status_throws_ApiException()
    {
        var http = Requests.Wrapper(StubHandler.Returning(HttpStatusCode.NotFound, "missing", "text/plain"));

        var ex = await Assert.ThrowsAsync<ApiException>(() => Streams.ToListAsync(http.SendForItemsAsync<Item>(Requests.Get())));

        Assert.Equal("missing", ex.Message);
    }
}

public class CompressionTests
{
    private const string Json = """{"id":7,"name":"Compressed product with a long name"}""";

    private static byte[] Compress(string encoding, byte[] data)
    {
        using var output = new MemoryStream();
        using (Stream compressor = encoding switch
        {
            "gzip" => new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true),
            "deflate" => new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true),
            _ => new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true)
        })
        {
            compressor.Write(data);
        }
        return output.ToArray();
    }

    /// <summary>A server that compresses its response when the client asks for it.</summary>
    private static StubHandler CompressingServer(string encoding, string body = Json) => new((request, _) =>
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        HttpContent content;

        if (request.Headers.AcceptEncoding.Any(e => e.Value == encoding))
        {
            content = new ByteArrayContent(Compress(encoding, bytes));
            content.Headers.ContentEncoding.Add(encoding);
        }
        else
        {
            content = new ByteArrayContent(bytes);
        }

        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    });

    private static HTTPClientWrapper Wrapper(StubHandler handler, bool compression = true)
        => new(new StubFactory(handler), Options.Create(new SmartHttpClientOptions { EnableCompression = compression }));

    [Fact]
    public async Task Off_by_default_so_requests_are_unchanged()
    {
        var handler = CompressingServer("gzip");

        var item = await Requests.Wrapper(handler).SendAsync<Item>(Requests.Get());

        Assert.Equal(7, item.Id);
        Assert.Empty(handler.Requests.Single().Headers.AcceptEncoding);
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("deflate")]
    [InlineData("br")]
    public async Task Compressed_responses_are_decompressed_for_every_method(string encoding)
    {
        var handler = CompressingServer(encoding);
        var http = Wrapper(handler);

        var typed = await http.SendAsync<Item>(Requests.Get());
        var result = await http.SendForResultAsync<Item>(Requests.Get());
        using var raw = await http.SendAsyncRaw(Requests.Get());
        await using var stream = await http.SendForStreamAsync(Requests.Get());
        using var reader = new StreamReader(stream.Content);

        Assert.Equal(7, typed.Id);
        Assert.Equal(7, result.Data!.Id);
        Assert.Equal(Json, result.RawContent);
        Assert.False(result.Headers.ContainsKey("Content-Encoding"));
        Assert.Equal(Json, await raw.Content.ReadAsStringAsync());
        Assert.Empty(raw.Content.Headers.ContentEncoding);
        Assert.Equal(Json, await reader.ReadToEndAsync());
        Assert.Equal(["gzip", "deflate", "br"], handler.Requests[0].Headers.AcceptEncoding.Select(e => e.Value));
    }

    [Fact]
    public async Task Servers_that_ignore_compression_still_work()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK, Json);

        var item = await Wrapper(handler).SendAsync<Item>(Requests.Get());

        Assert.Equal(7, item.Id);
    }

    [Fact]
    public async Task Compressed_error_bodies_are_readable()
    {
        var handler = new StubHandler((_, _) =>
        {
            var content = new ByteArrayContent(Compress("gzip", Encoding.UTF8.GetBytes("""{"title":"Bad input"}""")));
            content.Headers.ContentEncoding.Add("gzip");
            content.Headers.ContentType = new MediaTypeHeaderValue("application/problem+json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = content });
        });

        var ex = await Assert.ThrowsAsync<ApiException>(() => Wrapper(handler).SendAsync<Item>(Requests.Get()));

        Assert.Equal("Bad input", ex.Message);
    }

    [Fact]
    public async Task A_caller_supplied_Accept_Encoding_is_kept()
    {
        var handler = CompressingServer("gzip");

        await Wrapper(handler).SendAsync<Item>(Requests.Get(new Dictionary<string, string> { ["Accept-Encoding"] = "gzip" }));

        Assert.Equal(["gzip"], handler.Requests.Single().Headers.AcceptEncoding.Select(e => e.Value));
    }

    [Fact]
    public void Typical_json_shrinks_by_more_than_70_percent()
    {
        var products = Enumerable.Range(1, 200).Select(i => new { id = i, name = $"Product {i}", description = "A typical product description.", price = 9.99 + i });
        var json = JsonSerializer.SerializeToUtf8Bytes(products);

        var gzip = Compress("gzip", json);
        var brotli = Compress("br", json);

        Assert.True(gzip.Length < json.Length * 0.3, $"gzip {gzip.Length} of {json.Length}");
        Assert.True(brotli.Length < json.Length * 0.3, $"brotli {brotli.Length} of {json.Length}");
    }
}

public class HttpVersionTests
{
    [Fact]
    public async Task Default_version_is_unchanged()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);

        await Requests.Wrapper(handler).SendAsync(Requests.Get());

        Assert.Equal(HttpVersion.Version11, handler.Requests.Single().Version);
        Assert.Equal(HttpVersionPolicy.RequestVersionOrLower, handler.Requests.Single().VersionPolicy);
    }

    [Fact]
    public async Task Http2_can_be_requested_with_fallback()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var http = new HTTPClientWrapper(new StubFactory(handler), Options.Create(new SmartHttpClientOptions { HttpVersion = HttpVersion.Version20 }));

        await http.SendAsync(Requests.Get());

        Assert.Equal(HttpVersion.Version20, handler.Requests.Single().Version);
        Assert.Equal(HttpVersionPolicy.RequestVersionOrLower, handler.Requests.Single().VersionPolicy);
    }
}

public class RateLimitTests
{
    private static async Task<HttpResult<Item>> ResultWith(Action<HttpResponseMessage> configure, HttpStatusCode status = HttpStatusCode.OK)
    {
        var handler = new StubHandler((_, _) =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent("""{"id":1}""", Encoding.UTF8, "application/json") };
            configure(response);
            return Task.FromResult(response);
        });
        return await Requests.Wrapper(handler).SendForResultAsync<Item>(Requests.Get());
    }

    [Theory]
    [InlineData("X-RateLimit-Limit", "X-RateLimit-Remaining")]
    [InlineData("RateLimit-Limit", "RateLimit-Remaining")]
    [InlineData("x-ratelimit-limit-requests", "x-ratelimit-remaining-requests")]
    [InlineData("anthropic-ratelimit-requests-limit", "anthropic-ratelimit-requests-remaining")]
    public async Task Common_rate_limit_headers_are_read(string limitHeader, string remainingHeader)
    {
        var result = await ResultWith(r =>
        {
            r.Headers.Add(limitHeader, "100");
            r.Headers.Add(remainingHeader, "42");
        });

        Assert.Equal(100, result.RateLimitLimit);
        Assert.Equal(42, result.RateLimitRemaining);
        Assert.Null(result.RetryAfter);
    }

    [Fact]
    public async Task Retry_After_in_seconds_and_as_a_date()
    {
        var seconds = await ResultWith(r => r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30)), HttpStatusCode.TooManyRequests);
        var date = await ResultWith(r => r.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddMinutes(2)), HttpStatusCode.ServiceUnavailable);

        Assert.Equal(TimeSpan.FromSeconds(30), seconds.RetryAfter);
        Assert.InRange(date.RetryAfter!.Value, TimeSpan.FromSeconds(100), TimeSpan.FromSeconds(121));
        Assert.Equal(TimeSpan.FromSeconds(30), Assert.Throws<ApiException>(() => seconds.EnsureSuccess()).RetryAfter);
    }

    [Fact]
    public async Task SendAsync_puts_RetryAfter_on_the_exception()
    {
        var handler = new StubHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("slow down") };
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(5));
            return Task.FromResult(response);
        });

        var ex = await Assert.ThrowsAsync<ApiException>(() => Requests.Wrapper(handler).SendAsync<Item>(Requests.Get()));

        Assert.Equal(TimeSpan.FromSeconds(5), ex.RetryAfter);
    }

    [Fact]
    public async Task Missing_headers_give_nulls()
    {
        var result = await ResultWith(_ => { });

        Assert.Null(result.RateLimitLimit);
        Assert.Null(result.RateLimitRemaining);
        Assert.Null(result.RetryAfter);
    }
}

public class ResponseBodyTests
{
    private static Task<HttpResult<T>> Result<T>(byte[] body, string? mediaType, string? charset = null)
    {
        var handler = new StubHandler((_, _) =>
        {
            var content = new ByteArrayContent(body);
            if (mediaType is not null)
            {
                content.Headers.ContentType = new MediaTypeHeaderValue(mediaType) { CharSet = charset };
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });
        return Requests.Wrapper(handler).SendForResultAsync<T>(Requests.Get());
    }

    [Fact]
    public async Task Utf8_json_with_a_byte_order_mark_is_read()
    {
        var result = await Result<Item>([.. Encoding.UTF8.Preamble, .. """{"id":3,"name":"café"}"""u8], "application/json");

        Assert.True(result.IsSuccess, result.DeserializationError);
        Assert.Equal("café", result.Data!.Name);
        Assert.Equal("""{"id":3,"name":"café"}""", result.RawContent);
    }

    [Fact]
    public async Task Non_utf8_charsets_are_still_decoded()
    {
        var result = await Result<Item>(Encoding.Unicode.GetBytes("""{"id":4,"name":"naïve"}"""), "application/json", "utf-16");

        Assert.True(result.IsSuccess, result.DeserializationError);
        Assert.Equal("naïve", result.Data!.Name);
        Assert.Equal("""{"id":4,"name":"naïve"}""", result.RawContent);
    }

    [Fact]
    public async Task Whitespace_body_is_not_an_error_and_TryReadContentAs_reads_bytes()
    {
        var empty = await Result<Item>("  \n "u8.ToArray(), "application/json");
        var full = await Result<Item>("""{"id":5}"""u8.ToArray(), "application/json");

        Assert.True(empty.IsSuccess);
        Assert.Null(empty.Data);
        Assert.True(full.TryReadContentAs<Dictionary<string, int>>(out var asDictionary));
        Assert.Equal(5, asDictionary!["id"]);
    }

    [Fact]
    public async Task Request_body_is_sent_as_application_json_with_a_known_length()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);

        await Requests.Wrapper(handler).SendAsync(new HTTPClientRequest { BaseUri = Requests.Url, Method = HttpMethod.Post, RequestBody = new { Name = "é" } });

        var content = handler.Requests.Single().Content!;
        Assert.Equal("application/json", content.Headers.ContentType!.ToString());
        Assert.Equal("""{"Name":"\u00E9"}""", handler.Bodies.Single());   // unchanged from earlier versions
        Assert.Equal(Encoding.UTF8.GetByteCount(handler.Bodies.Single()!), content.Headers.ContentLength);
    }
}
