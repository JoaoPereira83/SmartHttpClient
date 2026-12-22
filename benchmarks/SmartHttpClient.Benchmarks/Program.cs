using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;

using SmartHttpClient;

BenchmarkSwitcher.FromAssembly(typeof(ResponseBenchmarks).Assembly).Run(args);

/// <summary>
/// Measures the time and memory SmartHttpClient adds on top of HttpClient. The "server" is an in-memory handler,
/// so the numbers are the library's cost only; a real network call adds milliseconds on top.
/// </summary>
[MemoryDiagnoser]
public class ResponseBenchmarks
{
    private HTTPClientWrapper _http = null!;
    private HTTPClientRequest _get = null!;
    private HTTPClientRequest _post = null!;

    /// <summary>Number of products in the response: 1 is a typical single-object call, 1000 is about 150 KB.</summary>
    [Params(1, 1000)]
    public int Items { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var products = Enumerable.Range(1, Items).Select(i => new Product
        {
            Id = i,
            Name = $"Product number {i}",
            Description = "A reasonably long description so the payload looks like a real API response.",
            Price = 9.99m + i,
            Tags = ["tools", "garden", "sale"]
        }).ToList();

        var json = JsonSerializer.SerializeToUtf8Bytes(products);
        var handler = new InMemoryHandler(json);
        _http = new HTTPClientWrapper(new Factory(handler));
        _get = new HTTPClientRequest { BaseUri = new Uri("https://api.example.com/products"), Method = HttpMethod.Get };
        _post = new HTTPClientRequest
        {
            BaseUri = new Uri("https://api.example.com/products"),
            Method = HttpMethod.Post,
            RequestBody = products
        };
    }

    [Benchmark(Baseline = true)]
    public Task<List<Product>> SendAsync_T() => _http.SendAsync<List<Product>>(_get);

    [Benchmark]
    public async Task<List<Product>?> SendForResultAsync_T() => (await _http.SendForResultAsync<List<Product>>(_get)).Data;

    [Benchmark]
    public Task<List<Product>> SendAsync_with_RequestBody() => _http.SendAsync<List<Product>>(_post);

    private sealed class InMemoryHandler(byte[] body) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Read the request body like a server would, so request serialization is measured too.
            if (request.Content is not null)
            {
                await request.Content.CopyToAsync(Stream.Null, cancellationToken);
            }

            var content = new ByteArrayContent(body);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content, RequestMessage = request };
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}

public sealed class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public decimal Price { get; set; }
    public List<string> Tags { get; set; } = [];
}

/// <summary>
/// Compares loading a large list in one go with streaming it item by item (SendForItemsAsync).
/// </summary>
[MemoryDiagnoser]
public class StreamingListBenchmarks
{
    private HTTPClientWrapper _http = null!;
    private HTTPClientRequest _get = null!;

    /// <summary>10,000 products is about 1.5 MB of JSON.</summary>
    [Params(10_000)]
    public int Items { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(Enumerable.Range(1, Items).Select(i => new Product
        {
            Id = i,
            Name = $"Product number {i}",
            Description = "A reasonably long description so the payload looks like a real API response.",
            Price = 9.99m + i,
            Tags = ["tools", "garden", "sale"]
        }));

        _http = new HTTPClientWrapper(new Factory(json));
        _get = new HTTPClientRequest { BaseUri = new Uri("https://api.example.com/products"), Method = HttpMethod.Get };
    }

    [Benchmark(Baseline = true)]
    public async Task<decimal> SendAsync_whole_list()
    {
        decimal total = 0;
        foreach (var product in await _http.SendAsync<List<Product>>(_get))
        {
            total += product.Price;
        }
        return total;
    }

    [Benchmark]
    public async Task<decimal> SendForItemsAsync_streamed()
    {
        decimal total = 0;
        await foreach (var product in _http.SendForItemsAsync<Product>(_get))
        {
            total += product.Price;
        }
        return total;
    }

    /// <summary>Serves the body as a stream, like a network connection, rather than one in-memory array.</summary>
    private sealed class Factory(byte[] body) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(body), disposeHandler: true);

        private sealed class Handler(byte[] body) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var content = new StreamContent(new MemoryStream(body, writable: false));
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content, RequestMessage = request });
            }
        }
    }
}
