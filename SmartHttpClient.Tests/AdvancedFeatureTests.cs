using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

using Polly;

using SmartHttpClient.Models;
using SmartHttpClient.Testing;
using SmartHttpClient.Utility;

namespace SmartHttpClient.Tests;

public class NamedClientTests
{
    private static ServiceProvider Build(StubHandler handler, Action<IHttpClientBuilder>? extra = null, Action<SmartHttpClientOptions>? options = null)
    {
        var services = new ServiceCollection();
        if (options is not null)
        {
            services.AddSmartHttpClientServices(options);
        }

        var builder = services.AddSmartHttpClient("api", client =>
        {
            client.BaseAddress = new Uri("https://staging.example.com/v2/");
            client.DefaultRequestHeaders.Add("X-Env", "staging");
        })
        .ConfigurePrimaryHttpMessageHandler(() => handler);

        extra?.Invoke(builder);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Named_client_supplies_base_address_and_default_headers()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK, """{"id":42}""");
        using var provider = Build(handler);
        var http = provider.GetRequiredService<IHTTPClientWrapper>();

        var item = await http.SendAsync<Item>(new HTTPClientRequest
        {
            ClientName = "api",
            BaseUri = new Uri("users/{id}", UriKind.Relative),
            PathParameters = new { Id = 42 },
            EndpointParams = new Dictionary<string, string> { ["expand"] = "orders" },
            Method = HttpMethod.Get
        });

        var sent = handler.Requests.Single();
        Assert.Equal(42, item.Id);
        Assert.Equal("https://staging.example.com/v2/users/42?expand=orders", sent.RequestUri!.AbsoluteUri);
        Assert.Equal(["staging"], sent.Headers.GetValues("X-Env"));
    }

    [Fact]
    public async Task DefaultClientName_applies_when_request_has_none()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        using var provider = Build(handler, options: o => o.DefaultClientName = "api");
        var http = provider.GetRequiredService<IHTTPClientWrapper>();

        await http.SendAsync(new HTTPClientRequest { BaseUri = new Uri("health", UriKind.Relative), Method = HttpMethod.Get });

        Assert.Equal("https://staging.example.com/v2/health", handler.Requests.Single().RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task Retries_from_Microsoft_resilience_handler_work()
    {
        var attempts = 0;
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(
            ++attempts < 3 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
        {
            Content = new StringContent("""{"id":7}""", System.Text.Encoding.UTF8, "application/json")
        }));

        using var provider = Build(handler, builder => builder.AddStandardResilienceHandler(o =>
        {
            o.Retry.Delay = TimeSpan.FromMilliseconds(1);
            o.Retry.BackoffType = DelayBackoffType.Constant;
            o.Retry.UseJitter = false;
        }));
        var http = provider.GetRequiredService<IHTTPClientWrapper>();

        var result = await http.SendForResultAsync<Item>(new HTTPClientRequest
        {
            ClientName = "api",
            BaseUri = new Uri("items", UriKind.Relative),
            Method = HttpMethod.Post,
            RequestBody = new { Name = "x" }
        });

        Assert.True(result.IsSuccess);
        Assert.Equal(7, result.Data!.Id);
        Assert.Equal(3, attempts);
        Assert.All(handler.Bodies, b => Assert.Equal("""{"Name":"x"}""", b));
    }
}

public class PathParameterTests
{
    private static async Task<Uri> Sent(string template, object parameters)
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        await Requests.Wrapper(handler).SendAsync(new HTTPClientRequest
        {
            BaseUri = new Uri(template),
            Method = HttpMethod.Get,
            PathParameters = parameters
        });
        return handler.Requests.Single().RequestUri!;
    }

    [Fact]
    public async Task Placeholders_are_filled_and_escaped()
    {
        var uri = await Sent("https://api.example.com/users/{id}/files/{name}", new Dictionary<string, object?> { ["id"] = 5, ["NAME"] = "a b/c" });

        Assert.Equal("/users/5/files/a%20b%2Fc", uri.AbsolutePath);
    }

    [Fact]
    public async Task Missing_value_throws_a_clear_error()
    {
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => Sent("https://api.example.com/users/{id}", new { Other = 1 }));

        Assert.Contains("{id}", ex.Message);
    }

    [Fact]
    public async Task Without_PathParameters_the_url_is_unchanged()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);

        await Requests.Wrapper(handler).SendAsync(new HTTPClientRequest { BaseUri = new Uri("https://api.example.com/a/b"), Method = HttpMethod.Get });

        Assert.Equal("https://api.example.com/a/b", handler.Requests.Single().RequestUri!.AbsoluteUri);
    }
}

public class HookTests
{
    private static HTTPClientWrapper Wrapper(StubHandler handler, Action<SmartHttpClientOptions> configure)
    {
        var options = new SmartHttpClientOptions();
        configure(options);
        return new HTTPClientWrapper(new StubFactory(handler), Options.Create(options));
    }

    [Fact]
    public async Task OnSendingRequest_can_change_the_request()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var http = Wrapper(handler, o => o.OnSendingRequest = (request, _) =>
        {
            request.Headers.Add("X-Correlation-Id", "abc-123");
            return Task.CompletedTask;
        });

        await http.SendAsync(Requests.Get());

        Assert.Equal(["abc-123"], handler.Requests.Single().Headers.GetValues("X-Correlation-Id"));
    }

    [Fact]
    public async Task OnResponseReceived_sees_every_response_including_errors()
    {
        var seen = new List<HttpStatusCode>();
        var http = Wrapper(StubHandler.Returning(HttpStatusCode.NotFound, "x", "text/plain"), o => o.OnResponseReceived = (response, _) =>
        {
            seen.Add(response.StatusCode);
            return Task.CompletedTask;
        });

        await Assert.ThrowsAsync<ApiException>(() => http.SendAsync(Requests.Get()));
        await http.SendForResultAsync<Item>(Requests.Get());
        using var raw = await http.SendAsyncRaw(Requests.Get());

        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound], seen);
    }

    [Fact]
    public async Task Hook_exceptions_reach_the_caller()
    {
        var http = Wrapper(StubHandler.Returning(HttpStatusCode.OK), o => o.OnSendingRequest = (_, _) => throw new InvalidOperationException("blocked"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => http.SendAsync(Requests.Get()));

        Assert.Equal("blocked", ex.Message);
    }
}

public class StreamingTests
{
    [Fact]
    public async Task Large_download_is_streamed_to_a_file()
    {
        var bytes = new byte[5 * 1024 * 1024];
        new Random(1).NextBytes(bytes);
        var http = new FakeHttpClientWrapper();
        http.When(HttpMethod.Get, "https://files.example.com/big.bin").RespondFile(bytes, "big.bin");
        var path = Path.Combine(Path.GetTempPath(), $"smarthttp-{Guid.NewGuid():N}.bin");

        try
        {
            await using (var download = await http.SendForStreamAsync(new HTTPClientRequest
            {
                BaseUri = new Uri("https://files.example.com/big.bin"),
                Method = HttpMethod.Get
            }))
            {
                Assert.True(download.IsSuccessStatusCode);
                Assert.Equal("big.bin", download.FileName);
                Assert.Equal(bytes.Length, download.ContentLength);
                Assert.Equal("application/octet-stream", download.ContentType);

                await download.SaveToFileAsync(path);
            }

            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Error_status_is_returned_and_EnsureSuccessAsync_throws()
    {
        var http = new FakeHttpClientWrapper();
        http.WhenAny().Respond(HttpStatusCode.Forbidden, """{"title":"No access"}""", "application/problem+json");

        await using var download = await http.SendForStreamAsync(Requests.Get());

        Assert.Equal(HttpStatusCode.Forbidden, download.StatusCode);
        var ex = await Assert.ThrowsAsync<ApiException>(() => download.EnsureSuccessAsync());
        Assert.Equal("No access", ex.Message);
    }

    [Fact]
    public async Task Timeout_waiting_for_headers_throws_HttpTimeoutException()
    {
        var http = new FakeHttpClientWrapper();
        http.WhenAny().TimeOut();

        await Assert.ThrowsAsync<HttpTimeoutException>(() => http.SendForStreamAsync(new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Get,
            Timeout = TimeSpan.FromMilliseconds(100)
        }));
    }

    private sealed class LegacyImplementation : IHTTPClientWrapper
    {
        public Task<T> SendAsync<T>(HTTPClientRequest request) => Task.FromResult(default(T)!);
        public Task SendAsync(HTTPClientRequest request) => Task.CompletedTask;
        public Task<HttpResponseMessage> SendAsyncRaw(HTTPClientRequest request)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("legacy") });
    }

    [Fact]
    public async Task Old_interface_implementations_get_a_working_SendForStreamAsync()
    {
        IHTTPClientWrapper http = new LegacyImplementation();

        await using var download = await http.SendForStreamAsync(Requests.Get());
        using var reader = new StreamReader(download.Content);

        Assert.Equal("legacy", await reader.ReadToEndAsync());
    }
}

public class SourceGeneratedJsonTests
{
    [Fact]
    public async Task Source_generated_context_works_for_requests_and_responses()
    {
        var options = new JsonSerializerOptions { TypeInfoResolver = TestJsonContext.Default };
        var http = new FakeHttpClientWrapper(new SmartHttpClientOptions { JsonSerializerOptions = options });
        http.WhenAny().Respond(HttpStatusCode.OK, """{"Id":9,"Name":"gen"}""", "application/json");

        var result = await http.SendForResultAsync<Item>(new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Post,
            RequestBody = new Item { Id = 1, Name = "req" }
        });

        Assert.Equal(9, result.Data!.Id);
        Assert.Equal("""{"Id":1,"Name":"req"}""", http.Requests.Single().Body);
    }
}

[JsonSerializable(typeof(Item))]
internal partial class TestJsonContext : JsonSerializerContext;

public class FakeHttpClientWrapperTests
{
    [Fact]
    public async Task Matches_by_method_and_url_and_records_requests()
    {
        var http = new FakeHttpClientWrapper();
        http.When(HttpMethod.Get, "https://api.example.com/items").RespondJson(new Item { Id = 1, Name = "first" });
        http.When(HttpMethod.Post, "/items").Respond(HttpStatusCode.Created);

        var item = await http.SendAsync<Item>(new HTTPClientRequest
        {
            BaseUri = new Uri("https://api.example.com/items"),
            Method = HttpMethod.Get,
            EndpointParams = new Dictionary<string, string> { ["page"] = "1" }
        });
        await http.SendAsync(new HTTPClientRequest
        {
            BaseUri = new Uri("https://api.example.com/items"),
            Method = HttpMethod.Post,
            RequestBody = new { Name = "new" },
            Headers = new Dictionary<string, string> { ["X-Tenant"] = "t1" }
        });

        Assert.Equal("first", item.Name);
        Assert.Equal(2, http.Requests.Count);
        Assert.Equal("https://api.example.com/items?page=1", http.Requests[0].Uri.AbsoluteUri);
        Assert.Equal("""{"Name":"new"}""", http.Requests[1].Body);
        Assert.Equal(["t1"], http.Requests[1].Headers["x-tenant"]);
    }

    [Fact]
    public async Task Query_is_compared_only_when_given()
    {
        var http = new FakeHttpClientWrapper();
        http.When(HttpMethod.Get, "/search?q=b").Respond(HttpStatusCode.OK, "b");
        http.When(HttpMethod.Get, "/search?q=a").Respond(HttpStatusCode.OK, "a");

        var a = await http.SendForResultAsync<string>(new HTTPClientRequest { BaseUri = new Uri("https://x.test/search?q=a"), Method = HttpMethod.Get });
        var b = await http.SendForResultAsync<string>(new HTTPClientRequest { BaseUri = new Uri("https://x.test/search?q=b"), Method = HttpMethod.Get });

        Assert.Equal("a", a.Data);
        Assert.Equal("b", b.Data);
    }

    [Fact]
    public async Task Error_responses_behave_like_production()
    {
        var http = new FakeHttpClientWrapper();
        http.When(HttpMethod.Post, "/people").Respond(HttpStatusCode.UnprocessableEntity,
            """{"errors":{"Age":["Must be over 18"]}}""", "application/problem+json");

        var ex = await Assert.ThrowsAsync<ApiException>(() => http.SendAsync(new HTTPClientRequest
        {
            BaseUri = new Uri("https://x.test/people"),
            Method = HttpMethod.Post
        }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, ex.StatusCode);
        Assert.Equal("Must be over 18", ex.Message);
    }

    [Fact]
    public async Task Unmatched_request_gives_a_clear_error()
    {
        var http = new FakeHttpClientWrapper();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => http.SendAsync(Requests.Get()));

        Assert.Contains("no response set up for GET https://api.example.com/items", ex.Message);
    }

    [Fact]
    public async Task Most_recent_setup_wins_and_WhenAny_is_the_fallback()
    {
        var http = new FakeHttpClientWrapper();
        http.WhenAny().Respond(HttpStatusCode.NotFound);
        http.When(HttpMethod.Get, "/items").Respond(HttpStatusCode.OK, "old");
        http.When(HttpMethod.Get, "/items").Respond(HttpStatusCode.OK, "new");

        var items = await http.SendForResultAsync<string>(Requests.Get());
        var other = await http.SendForResultAsync<string>(new HTTPClientRequest { BaseUri = new Uri("https://x.test/other"), Method = HttpMethod.Get });

        Assert.Equal("new", items.Data);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Fact]
    public async Task Network_failure_and_timeout_can_be_simulated()
    {
        var http = new FakeHttpClientWrapper();
        http.When(HttpMethod.Get, "/down").Throw(new HttpRequestException("No such host"));
        http.When(HttpMethod.Get, "/slow").TimeOut();

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            http.SendAsync(new HTTPClientRequest { BaseUri = new Uri("https://x.test/down"), Method = HttpMethod.Get }));
        await Assert.ThrowsAsync<HttpTimeoutException>(() =>
            http.SendAsync(new HTTPClientRequest { BaseUri = new Uri("https://x.test/slow"), Method = HttpMethod.Get, Timeout = TimeSpan.FromMilliseconds(100) }));
    }

    [Fact]
    public async Task Base_address_allows_relative_urls()
    {
        var http = new FakeHttpClientWrapper(new Uri("https://api.example.com/v1/"));
        http.When(HttpMethod.Get, "https://api.example.com/v1/users/3").RespondJson(new Item { Id = 3 });

        var item = await http.SendAsync<Item>(new HTTPClientRequest
        {
            BaseUri = new Uri("users/{id}", UriKind.Relative),
            PathParameters = new { Id = 3 },
            Method = HttpMethod.Get
        });

        Assert.Equal(3, item.Id);
    }

    [Fact]
    public async Task RespondWith_can_vary_by_attempt()
    {
        var attempt = 0;
        var http = new FakeHttpClientWrapper();
        http.WhenAny().RespondWith(_ => new HttpResponseMessage(++attempt == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));

        var first = await http.SendForResultAsync<Item>(Requests.Get());
        var second = await http.SendForResultAsync<Item>(Requests.Get());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
    }
}

public class ConcurrencyTests
{
    [Fact]
    public async Task Many_simultaneous_first_requests_share_new_options_safely()
    {
        for (var round = 0; round < 20; round++)
        {
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var http = new FakeHttpClientWrapper(new SmartHttpClientOptions { JsonSerializerOptions = options });
            http.WhenAny().Respond(HttpStatusCode.OK, """{"id":1}""", "application/json");

            var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => http.SendForResultAsync<Item>(new HTTPClientRequest
            {
                BaseUri = Requests.Url,
                Method = HttpMethod.Post,
                RequestBody = new Item { Id = 1 }
            })));

            Assert.All(results, r => Assert.Equal(1, r.Data!.Id));
        }
    }
}
