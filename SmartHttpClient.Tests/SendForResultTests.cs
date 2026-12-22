using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Serialization;

using SmartHttpClient.Models;
using SmartHttpClient.Utility;

namespace SmartHttpClient.Tests;

public class SendForResultTests
{
    private static StubHandler Respond(int status, string? body, string? mediaType, Action<HttpResponseMessage>? configure = null)
        => new((_, _) =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)status);
            if (body is not null)
            {
                var content = new StringContent(body);
                content.Headers.ContentType = mediaType is null ? null : new MediaTypeHeaderValue(mediaType);
                response.Content = content;
            }
            configure?.Invoke(response);
            return Task.FromResult(response);
        });

    private static Task<HttpResult<T>> Send<T>(StubHandler handler)
        => Requests.Wrapper(handler).SendForResultAsync<T>(Requests.Get());

    // ---- Success -------------------------------------------------------------------------------

    [Fact]
    public async Task Success_returns_data_status_raw_body_and_headers()
    {
        var handler = Respond(200, """{"id":7,"name":"Widget"}""", "application/json",
            r => r.Headers.Add("X-Request-Id", "req-1"));

        var result = await Send<Item>(handler);

        Assert.True(result.IsSuccess);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal(7, result.Data!.Id);
        Assert.Equal("""{"id":7,"name":"Widget"}""", result.RawContent);
        Assert.Equal("application/json", result.ContentType);
        Assert.Equal(["req-1"], result.Headers["x-request-id"]);
        Assert.Contains("Content-Type", result.Headers.Keys);
        Assert.True(result.Elapsed >= TimeSpan.Zero);
        Assert.Null(result.ErrorMessage);
        Assert.Null(result.DeserializationError);
    }

    [Fact]
    public async Task No_content_is_success_with_null_data()
    {
        var result = await Send<Item>(Respond(204, null, null));

        Assert.True(result.IsSuccess);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Json_without_content_type_is_still_read()
    {
        var result = await Send<Item>(Respond(200, """{"id":1,"name":"x"}""", null));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Data!.Id);
    }

    [Fact]
    public async Task String_type_returns_the_raw_body()
    {
        var result = await Send<string>(Respond(200, "plain text", "text/plain"));

        Assert.True(result.IsSuccess);
        Assert.Equal("plain text", result.Data);
    }

    [Fact]
    public async Task File_download_returns_file_response()
    {
        var handler = new StubHandler((_, _) =>
        {
            var content = new ByteArrayContent([9, 8, 7]);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = "invoice.pdf" };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });

        var result = await Send<FileResponse>(handler);

        Assert.True(result.IsSuccess);
        Assert.Equal("invoice.pdf", result.Data!.FileName);
        Assert.Equal(new byte[] { 9, 8, 7 }, result.Data.FileContent);
        Assert.Null(result.RawContent);
    }

    // ---- Error status codes: returned, never thrown --------------------------------------------

    [Fact]
    public async Task Status_422_returns_result_with_readable_errors()
    {
        const string body = """{"title":"Unprocessable","errors":{"Age":["Must be over 18"]}}""";

        var result = await Send<Item>(Respond(422, body, "application/problem+json"));

        Assert.False(result.IsSuccess);
        Assert.False(result.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, result.StatusCode);
        Assert.Null(result.Data);
        Assert.Equal(body, result.RawContent);
        Assert.Contains("Must be over 18", result.ErrorMessage);
        Assert.Null(result.DeserializationError);
    }

    [Fact]
    public async Task Error_body_can_be_read_as_a_custom_error_model()
    {
        var result = await Send<Item>(Respond(422, """{"title":"Unprocessable","errors":{"Age":["Must be over 18"]}}""", "application/problem+json"));

        Assert.True(result.TryReadContentAs<ValidationProblem>(out var problem));
        Assert.Equal("Must be over 18", problem!.Errors["Age"][0]);
    }

    [Fact]
    public async Task Status_500_html_returns_result()
    {
        var result = await Send<Item>(Respond(500, "<html>Server Error</html>", "text/html"));

        Assert.Equal(HttpStatusCode.InternalServerError, result.StatusCode);
        Assert.Equal("<html>Server Error</html>", result.RawContent);
        Assert.Equal("HTTP 500 Internal Server Error: <html>Server Error</html>", result.ErrorMessage);
    }

    [Fact]
    public async Task EnsureSuccess_throws_ApiException_for_error_status()
    {
        var result = await Send<Item>(Respond(404, "not found", "text/plain"));

        var ex = Assert.Throws<ApiException>(() => result.EnsureSuccess());

        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Equal("not found", ex.ResponseContent);
    }

    [Fact]
    public async Task EnsureSuccess_returns_data_on_success()
    {
        var result = await Send<Item>(Respond(200, """{"id":5}""", "application/json"));

        Assert.Equal(5, result.EnsureSuccess()!.Id);
    }

    // ---- 2xx bodies that are not a T: reported, never thrown -----------------------------------

    [Theory]
    [InlineData("""[{"id":1}]""", "application/json", "could not be read as Item")]
    [InlineData("""{"id":"abc"}""", "application/json", "could not be read as Item")]
    [InlineData("""{"id":1""", "application/json", "could not be read as Item")]
    [InlineData("<html>Login page</html>", "text/html", "server returned 'text/html'")]
    [InlineData("OK", "text/plain", "server returned 'text/plain'")]
    [InlineData("null", "application/json", "JSON body was null")]
    public async Task Body_that_is_not_the_expected_type_is_reported(string body, string mediaType, string expectedError)
    {
        var result = await Send<Item>(Respond(200, body, mediaType));

        Assert.False(result.IsSuccess);
        Assert.True(result.IsSuccessStatusCode);
        Assert.Null(result.Data);
        Assert.Equal(body, result.RawContent);
        Assert.Contains(expectedError, result.DeserializationError);
        Assert.Throws<ApiException>(() => result.EnsureSuccess());
    }

    [Fact]
    public async Task Wrong_shape_is_reported_when_type_uses_JsonRequired()
    {
        var result = await Send<StrictItem>(Respond(200, """{"orderId":5,"total":9.99}""", "application/json"));

        Assert.False(result.IsSuccess);
        Assert.Contains("could not be read as StrictItem", result.DeserializationError);
    }

    // ---- Failures with no response still throw ------------------------------------------------

    [Fact]
    public async Task Timeout_still_throws_HttpTimeoutException()
    {
        var handler = new StubHandler(async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var request = new HTTPClientRequest { BaseUri = Requests.Url, Method = HttpMethod.Get, Timeout = TimeSpan.FromMilliseconds(100) };

        await Assert.ThrowsAsync<HttpTimeoutException>(() => Requests.Wrapper(handler).SendForResultAsync<Item>(request));
    }

    [Fact]
    public async Task Network_failure_still_throws_HttpRequestException()
    {
        var handler = new StubHandler((_, _) => throw new HttpRequestException("No such host"));

        await Assert.ThrowsAsync<HttpRequestException>(() => Send<Item>(handler));
    }

    // ---- Compatibility -------------------------------------------------------------------------

    private sealed class LegacyImplementation(HttpResponseMessage response) : IHTTPClientWrapper
    {
        public Task<T> SendAsync<T>(HTTPClientRequest request) => Task.FromResult(default(T)!);
        public Task SendAsync(HTTPClientRequest request) => Task.CompletedTask;
        public Task<HttpResponseMessage> SendAsyncRaw(HTTPClientRequest request) => Task.FromResult(response);
    }

    [Fact]
    public async Task Old_interface_implementations_get_a_working_SendForResultAsync()
    {
        var response = new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
        {
            Content = new StringContent("invalid", System.Text.Encoding.UTF8, "text/plain")
        };
        IHTTPClientWrapper wrapper = new LegacyImplementation(response);

        var result = await wrapper.SendForResultAsync<Item>(Requests.Get());

        Assert.Equal(HttpStatusCode.UnprocessableEntity, result.StatusCode);
        Assert.Equal("invalid", result.ErrorMessage);
    }

    public sealed class ValidationProblem
    {
        public string? Title { get; set; }
        public Dictionary<string, string[]> Errors { get; set; } = [];
    }

    public sealed class StrictItem
    {
        [JsonRequired]
        public int Id { get; set; }
    }
}
