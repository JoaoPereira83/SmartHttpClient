using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Microsoft.Extensions.DependencyInjection;

using SmartHttpClient.Enum;
using SmartHttpClient.Models;
using SmartHttpClient.Utility;

namespace SmartHttpClient.Tests;

public class ResponseTests
{
    [Fact]
    public async Task Deserializes_json_case_insensitively()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK, """{"id":7,"name":"Widget"}""");

        var item = await Requests.Wrapper(handler).SendAsync<Item>(Requests.Get());

        Assert.Equal(7, item.Id);
        Assert.Equal("Widget", item.Name);
    }

    [Fact]
    public async Task Deserializes_plus_json_media_types()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK, """{"id":1}""", "application/vnd.api+json");

        var item = await Requests.Wrapper(handler).SendAsync<Item>(Requests.Get());

        Assert.Equal(1, item.Id);
    }

    [Fact]
    public async Task Empty_json_body_returns_default()
    {
        var handler = new StubHandler((_, _) =>
        {
            var content = new ByteArrayContent([]);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });

        var item = await Requests.Wrapper(handler).SendAsync<Item>(Requests.Get());

        Assert.Null(item);
    }

    [Fact]
    public async Task Returns_file_response_for_content_disposition()
    {
        var handler = new StubHandler((_, _) =>
        {
            var content = new ByteArrayContent([1, 2, 3]);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = "\"report.pdf\"" };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });

        var file = await Requests.Wrapper(handler).SendAsync<FileResponse>(Requests.Get());

        Assert.Equal("report.pdf", file.FileName);
        Assert.Equal(new byte[] { 1, 2, 3 }, file.FileContent);
    }

    [Fact]
    public async Task SendAsyncRaw_returns_error_responses_without_throwing()
    {
        var handler = StubHandler.Returning(HttpStatusCode.NotFound, "missing", "text/plain");

        using var response = await Requests.Wrapper(handler).SendAsyncRaw(Requests.Get());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("missing", await response.Content.ReadAsStringAsync());
    }
}

public class ErrorTests
{
    [Fact]
    public async Task Error_status_throws_ApiException_not_plain_Exception()
    {
        var handler = StubHandler.Returning(HttpStatusCode.BadRequest, "bad input", "text/plain");

        var ex = await Assert.ThrowsAsync<ApiException>(() => Requests.Wrapper(handler).SendAsync<Item>(Requests.Get()));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal("bad input", ex.Message);
        Assert.Equal("bad input", ex.ResponseContent);
    }

    [Fact]
    public async Task NonGeneric_SendAsync_throws_ApiException()
    {
        var handler = StubHandler.Returning(HttpStatusCode.Conflict, "taken", "text/plain");

        var ex = await Assert.ThrowsAsync<ApiException>(() => Requests.Wrapper(handler).SendAsync(Requests.Get()));

        Assert.Equal(HttpStatusCode.Conflict, ex.StatusCode);
    }

    [Fact]
    public async Task Problem_details_errors_are_parsed()
    {
        const string problem = """{"title":"Validation failed","status":400,"errors":{"Name":["Name is required"]}}""";
        var handler = StubHandler.Returning(HttpStatusCode.BadRequest, problem, "application/problem+json");

        var ex = await Assert.ThrowsAsync<ApiException>(() => Requests.Wrapper(handler).SendAsync(Requests.Get()));

        Assert.Contains("Validation failed", ex.Message);
        Assert.Contains("Name is required", ex.Message);
        Assert.Equal(problem, ex.ResponseContent);
    }

    [Fact]
    public async Task Other_media_types_use_fallback_message()
    {
        var handler = StubHandler.Returning(HttpStatusCode.InternalServerError, "<h1>oops</h1>", "text/html");

        var ex = await Assert.ThrowsAsync<ApiException>(() => Requests.Wrapper(handler).SendAsync(Requests.Get()));

        Assert.Equal("HTTP 500 Internal Server Error: <h1>oops</h1>", ex.Message);
    }

    [Fact]
    public async Task Timeout_throws_HttpTimeoutException()
    {
        var handler = new StubHandler(async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var request = new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Get,
            Timeout = TimeSpan.FromMilliseconds(100)
        };

        var ex = await Assert.ThrowsAsync<HttpTimeoutException>(() => Requests.Wrapper(handler).SendAsync<Item>(request));

        Assert.Equal(HttpStatusCode.RequestTimeout, ex.StatusCode);
        Assert.IsAssignableFrom<TaskCanceledException>(ex.InnerException);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_reported_as_timeout()
    {
        var handler = new StubHandler(async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Requests.Wrapper(handler).SendAsync<Item>(Requests.Get(), cts.Token));

        Assert.IsNotType<HttpTimeoutException>(ex);
    }

    [Fact]
    public async Task Null_request_throws_ArgumentNullException()
    {
        var wrapper = Requests.Wrapper(StubHandler.Returning(HttpStatusCode.OK));

        await Assert.ThrowsAsync<ArgumentNullException>(() => wrapper.SendAsync<Item>(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => wrapper.SendAsync(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => wrapper.SendAsyncRaw(null!));
    }
}

public class RequestTests
{
    [Fact]
    public async Task Custom_headers_are_sent_once()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);

        await Requests.Wrapper(handler).SendAsync(Requests.Get(new Dictionary<string, string> { ["X-Tenant"] = "abc" }));

        Assert.Equal(["abc"], handler.Requests.Single().Headers.GetValues("X-Tenant"));
    }

    [Fact]
    public async Task Content_type_header_is_applied_to_body()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var request = new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Post,
            RequestBody = new { Name = "x" },
            Headers = new Dictionary<string, string> { ["Content-Type"] = "application/vnd.custom+json" }
        };

        await Requests.Wrapper(handler).SendAsync(request);

        var sent = handler.Requests.Single();
        Assert.Equal("application/vnd.custom+json", sent.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("""{"Name":"x"}""", handler.Bodies.Single());
    }

    [Fact]
    public async Task Request_body_is_serialized_as_json()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var request = new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Post,
            RequestBody = new Item { Id = 3, Name = null }
        };

        await Requests.Wrapper(handler).SendAsync(request);

        Assert.Equal("application/json", handler.Requests.Single().Content!.Headers.ContentType!.MediaType);
        Assert.Equal("""{"Id":3}""", handler.Bodies.Single());
    }

    [Fact]
    public async Task Accept_defaults_to_json()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);

        await Requests.Wrapper(handler).SendAsync(Requests.Get());

        Assert.Equal("application/json", handler.Requests.Single().Headers.Accept.Single().MediaType);
    }

    [Fact]
    public async Task Custom_accept_header_replaces_default()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);

        await Requests.Wrapper(handler).SendAsync(Requests.Get(new Dictionary<string, string> { ["Accept"] = "text/csv" }));

        Assert.Equal("text/csv", handler.Requests.Single().Headers.Accept.Single().MediaType);
    }

    [Theory]
    [InlineData(AuthenticationMethod.Bearer, "Bearer", "token-123")]
    [InlineData(AuthenticationMethod.ApiKey, "ApiKey", "key-456")]
    [InlineData(AuthenticationMethod.Basic, "Basic", "dXNlcjpwYXNz")]
    public async Task Authenticator_sets_authorization_header(AuthenticationMethod method, string scheme, string parameter)
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var request = new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Get,
            Authenticator = new Authenticator
            {
                Auth = method,
                AccessToken = "token-123",
                ApiKey = "key-456",
                Username = "user",
                Password = "pass"
            }
        };

        await Requests.Wrapper(handler).SendAsync(request);

        var auth = handler.Requests.Single().Headers.Authorization!;
        Assert.Equal(scheme, auth.Scheme);
        Assert.Equal(parameter, auth.Parameter);
    }

    [Fact]
    public async Task Explicit_authorization_header_wins_over_authenticator()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var request = new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Get,
            Headers = new Dictionary<string, string> { ["Authorization"] = "Custom abc" },
            Authenticator = new Authenticator { Auth = AuthenticationMethod.Bearer, AccessToken = "ignored" }
        };

        await Requests.Wrapper(handler).SendAsync(request);

        Assert.Equal(["Custom abc"], handler.Requests.Single().Headers.GetValues("Authorization"));
    }

    [Fact]
    public async Task Endpoint_params_become_camel_case_query_string()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var request = new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Get,
            EndpointParams = new { PageSize = 10, Search = "a b", Empty = (string?)null }
        };

        await Requests.Wrapper(handler).SendAsync(request);

        Assert.Equal("https://api.example.com/items?pageSize=10&search=a%20b", handler.Requests.Single().RequestUri!.AbsoluteUri);
    }
}

public class RequestReuseTests
{
    [Fact]
    public async Task Request_with_HttpContent_can_be_sent_twice()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var request = new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Post,
            HttpContent = new StringContent("hello")
        };
        var wrapper = Requests.Wrapper(handler);

        await wrapper.SendAsync(request);
        await wrapper.SendAsync(request);

        Assert.Equal(["hello", "hello"], handler.Bodies);
    }

    [Fact]
    public async Task Request_with_HttpContent_can_be_retried_after_an_error()
    {
        var attempts = 0;
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(
            ++attempts == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)));
        var request = new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Post,
            HttpContent = new FormUrlEncodedContent([new("name", "x")])
        };
        var wrapper = Requests.Wrapper(handler);

        var first = await wrapper.SendForResultAsync<Item>(request);
        var second = await wrapper.SendForResultAsync<Item>(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, first.StatusCode);
        Assert.True(second.IsSuccess);
        Assert.Equal(["name=x", "name=x"], handler.Bodies);
    }

    [Fact]
    public async Task Request_with_RequestBody_can_be_sent_twice()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var request = new HTTPClientRequest { BaseUri = Requests.Url, Method = HttpMethod.Post, RequestBody = new { Id = 1 } };
        var wrapper = Requests.Wrapper(handler);

        await wrapper.SendAsync(request);
        await wrapper.SendAsync(request);

        Assert.Equal(["""{"Id":1}""", """{"Id":1}"""], handler.Bodies);
    }

    [Fact]
    public async Task Caller_content_headers_appear_in_result()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var request = new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Post,
            HttpContent = new StringContent("<a/>", System.Text.Encoding.UTF8, "application/xml")
        };

        var result = await Requests.Wrapper(handler).SendForResultAsync<string>(request);

        Assert.StartsWith("application/xml", result.RequestHeaders["Content-Type"].Single());
    }
}

public class CompatibilityTests
{
    /// <summary>
    /// A class written against the 1.0.8 interface (three methods only) must still compile and work.
    /// </summary>
    private sealed class LegacyImplementation : IHTTPClientWrapper
    {
        public Task<T> SendAsync<T>(HTTPClientRequest request) => Task.FromResult(default(T)!);
        public Task SendAsync(HTTPClientRequest request) => Task.CompletedTask;
        public Task<HttpResponseMessage> SendAsyncRaw(HTTPClientRequest request)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
    }

    [Fact]
    public async Task Implementations_of_the_old_interface_get_cancellation_overloads()
    {
        IHTTPClientWrapper wrapper = new LegacyImplementation();

        using var response = await wrapper.SendAsyncRaw(Requests.Get(), CancellationToken.None);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    [Fact]
    public void AddSmartHttpClientServices_registers_the_wrapper()
    {
        using var provider = new ServiceCollection().AddSmartHttpClientServices().BuildServiceProvider();

        Assert.IsType<HTTPClientWrapper>(provider.GetRequiredService<IHTTPClientWrapper>());
    }

    [Fact]
    public void ApiException_still_has_original_constructor()
    {
        var ex = new ApiException("msg", HttpStatusCode.BadGateway);

        Assert.Equal("msg", ex.Message);
        Assert.Equal(HttpStatusCode.BadGateway, ex.StatusCode);
        Assert.IsAssignableFrom<ApiException>(new HttpTimeoutException("t"));
    }
}
