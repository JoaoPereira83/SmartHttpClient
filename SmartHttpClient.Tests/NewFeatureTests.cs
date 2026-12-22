using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using SmartHttpClient.Enum;
using SmartHttpClient.Models;

namespace SmartHttpClient.Tests;

public class JsonSettingsTests
{
    public enum Colour { Red, Green }

    public sealed class Paint
    {
        public string? DisplayName { get; set; }
        public Colour Colour { get; set; }
    }

    private static readonly JsonSerializerOptions WebWithEnums = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static HTTPClientWrapper Wrapper(StubHandler handler, JsonSerializerOptions? global)
        => new(new StubFactory(handler), Options.Create(new SmartHttpClientOptions { JsonSerializerOptions = global }));

    private static HTTPClientRequest Post(object body, JsonSerializerOptions? perRequest = null) => new()
    {
        BaseUri = Requests.Url,
        Method = HttpMethod.Post,
        RequestBody = body,
        JsonSerializerOptions = perRequest
    };

    [Fact]
    public async Task Default_is_unchanged_PascalCase()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);

        await Wrapper(handler, null).SendAsync(Post(new Paint { DisplayName = "x", Colour = Colour.Green }));

        Assert.Equal("""{"DisplayName":"x","Colour":1}""", handler.Bodies.Single());
    }

    [Fact]
    public async Task Global_settings_apply_to_request_body()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);

        await Wrapper(handler, WebWithEnums).SendAsync(Post(new Paint { DisplayName = "x", Colour = Colour.Green }));

        Assert.Equal("""{"displayName":"x","colour":"Green"}""", handler.Bodies.Single());
    }

    [Fact]
    public async Task Global_settings_apply_to_responses()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK, """{"displayName":"x","colour":"Green"}""");

        var paint = await Wrapper(handler, WebWithEnums).SendAsync<Paint>(Requests.Get());
        var result = await Wrapper(handler, WebWithEnums).SendForResultAsync<Paint>(Requests.Get());

        Assert.Equal(Colour.Green, paint.Colour);
        Assert.Equal(Colour.Green, result.Data!.Colour);
    }

    [Fact]
    public async Task Per_request_settings_override_global()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var pascal = new JsonSerializerOptions();

        await Wrapper(handler, WebWithEnums).SendAsync(Post(new Paint { DisplayName = "x" }, pascal));

        Assert.Equal("""{"DisplayName":"x","Colour":0}""", handler.Bodies.Single());
    }

    [Fact]
    public async Task TryReadContentAs_uses_the_same_settings()
    {
        var handler = StubHandler.Returning(HttpStatusCode.BadRequest, """{"colour":"Red"}""");

        var result = await Wrapper(handler, WebWithEnums).SendForResultAsync<Paint>(Requests.Get());

        Assert.True(result.TryReadContentAs<Paint>(out var paint));
        Assert.Equal(Colour.Red, paint!.Colour);
    }

    [Fact]
    public void Registration_with_settings_injects_them()
    {
        using var provider = new ServiceCollection()
            .AddSmartHttpClientServices(o => o.JsonSerializerOptions = WebWithEnums)
            .BuildServiceProvider();

        Assert.IsType<HTTPClientWrapper>(provider.GetRequiredService<IHTTPClientWrapper>());
        Assert.Same(WebWithEnums, provider.GetRequiredService<IOptions<SmartHttpClientOptions>>().Value.JsonSerializerOptions);
    }

    [Fact]
    public void Old_style_manual_registration_still_works()
    {
        var services = new ServiceCollection();
        services.AddHttpClient();
        services.AddTransient<IHTTPClientWrapper, HTTPClientWrapper>();

        using var provider = services.BuildServiceProvider();

        Assert.IsType<HTTPClientWrapper>(provider.GetRequiredService<IHTTPClientWrapper>());
    }

    [Fact]
    public void Registration_without_options_uses_the_original_constructor()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHttpClientFactory>(new StubFactory(StubHandler.Returning(HttpStatusCode.OK)));
        services.AddTransient<IHTTPClientWrapper, HTTPClientWrapper>();

        using var provider = services.BuildServiceProvider();

        Assert.IsType<HTTPClientWrapper>(provider.GetRequiredService<IHTTPClientWrapper>());
    }
}

public class ApiKeyPlacementTests
{
    private static HTTPClientRequest WithKey(string? header, string? query) => new()
    {
        BaseUri = Requests.Url,
        Method = HttpMethod.Get,
        Authenticator = new Authenticator
        {
            Auth = AuthenticationMethod.ApiKey,
            ApiKey = "secret-key",
            ApiKeyHeaderName = header,
            ApiKeyQueryParameterName = query
        }
    };

    [Fact]
    public async Task Default_is_unchanged_Authorization_ApiKey()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);

        await Requests.Wrapper(handler).SendAsync(WithKey(null, null));

        var sent = handler.Requests.Single();
        Assert.Equal("ApiKey secret-key", sent.Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task Key_can_go_in_a_custom_header()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);

        await Requests.Wrapper(handler).SendAsync(WithKey("X-Api-Key", null));

        var sent = handler.Requests.Single();
        Assert.Equal(["secret-key"], sent.Headers.GetValues("X-Api-Key"));
        Assert.Null(sent.Headers.Authorization);
    }

    [Fact]
    public async Task Key_can_go_in_the_query_string()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var request = WithKey(null, "api_key");
        request = new HTTPClientRequest
        {
            BaseUri = request.BaseUri,
            Method = request.Method,
            Authenticator = request.Authenticator,
            EndpointParams = new { Page = 2 }
        };

        await Requests.Wrapper(handler).SendAsync(request);

        var sent = handler.Requests.Single();
        Assert.Equal("?page=2&api_key=secret-key", sent.RequestUri!.Query);
        Assert.Null(sent.Headers.Authorization);
    }

    [Fact]
    public async Task Key_can_go_in_both()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);

        await Requests.Wrapper(handler).SendAsync(WithKey("X-Api-Key", "api_key"));

        var sent = handler.Requests.Single();
        Assert.Equal("?api_key=secret-key", sent.RequestUri!.Query);
        Assert.Equal(["secret-key"], sent.Headers.GetValues("X-Api-Key"));
    }

    [Fact]
    public async Task Explicit_header_wins_over_authenticator()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var source = WithKey("X-Api-Key", null);
        var request = new HTTPClientRequest
        {
            BaseUri = source.BaseUri,
            Method = source.Method,
            Authenticator = source.Authenticator,
            Headers = new Dictionary<string, string> { ["X-Api-Key"] = "explicit" }
        };

        await Requests.Wrapper(handler).SendAsync(request);

        Assert.Equal(["explicit"], handler.Requests.Single().Headers.GetValues("X-Api-Key"));
    }

    [Fact]
    public async Task Key_is_hidden_in_the_result()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);

        var result = await Requests.Wrapper(handler).SendForResultAsync<Item>(WithKey("X-Api-Key", "api_key"));

        Assert.Equal(["***"], result.RequestHeaders["X-Api-Key"]);
        Assert.Equal("?api_key=***", result.RequestUri!.Query);
        Assert.DoesNotContain("secret-key", result.RequestUri.ToString());
    }

    [Fact]
    public async Task Placement_settings_are_ignored_for_other_methods()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var request = new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Get,
            Authenticator = new Authenticator
            {
                Auth = AuthenticationMethod.Bearer,
                AccessToken = "token",
                ApiKey = "secret-key",
                ApiKeyHeaderName = "X-Api-Key",
                ApiKeyQueryParameterName = "api_key"
            }
        };

        await Requests.Wrapper(handler).SendAsync(request);

        var sent = handler.Requests.Single();
        Assert.Equal("Bearer token", sent.Headers.Authorization!.ToString());
        Assert.False(sent.Headers.Contains("X-Api-Key"));
        Assert.Equal("", sent.RequestUri!.Query);
    }
}

public class ResponseSizeTests
{
    [Fact]
    public async Task Size_is_the_body_length_in_bytes()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK, """{"name":"café"}""");

        var result = await Requests.Wrapper(handler).SendForResultAsync<Item>(Requests.Get());

        Assert.Equal(16, result.ContentLength); // "é" is 2 bytes in UTF-8
    }

    [Fact]
    public async Task Size_is_reported_for_errors_and_empty_bodies()
    {
        var error = await Requests.Wrapper(StubHandler.Returning(HttpStatusCode.NotFound, "nope", "text/plain"))
            .SendForResultAsync<Item>(Requests.Get());
        var empty = await Requests.Wrapper(StubHandler.Returning(HttpStatusCode.NoContent))
            .SendForResultAsync<Item>(Requests.Get());

        Assert.Equal(4, error.ContentLength);
        Assert.Equal(0, empty.ContentLength);
    }

    [Fact]
    public async Task Size_is_reported_for_files()
    {
        var handler = new StubHandler((_, _) =>
        {
            var content = new ByteArrayContent(new byte[1024]);
            content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = "a.bin" };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });

        var result = await Requests.Wrapper(handler).SendForResultAsync<FileResponse>(Requests.Get());

        Assert.Equal(1024, result.ContentLength);
    }
}

public class HttpContentFactoryTests
{
    private static HTTPClientRequest Post(HttpContent content) => new()
    {
        BaseUri = Requests.Url,
        Method = HttpMethod.Post,
        HttpContent = content
    };

    [Fact]
    public async Task Form_url_encoded_from_pairs()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);

        await Requests.Wrapper(handler).SendAsync(Post(HttpContentFactory.FormUrlEncoded(
            [new("grant_type", "client_credentials"), new("scope", "read write")])));

        Assert.Equal("grant_type=client_credentials&scope=read+write", handler.Bodies.Single());
        Assert.Equal("application/x-www-form-urlencoded", handler.Requests.Single().Content!.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Form_url_encoded_from_object_is_culture_independent()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var original = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new("pt-PT");
        try
        {
            await Requests.Wrapper(handler).SendAsync(Post(HttpContentFactory.FormUrlEncoded(new { Amount = 1.5m, Note = (string?)null })));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = original;
        }

        Assert.Equal("amount=1.5", handler.Bodies.Single());
    }

    [Fact]
    public async Task Multipart_with_fields_files_and_json()
    {
        var path = Path.Combine(Path.GetTempPath(), $"smarthttp-{Guid.NewGuid():N}.pdf");
        await File.WriteAllTextAsync(path, "%PDF-fake");
        try
        {
            var handler = StubHandler.Returning(HttpStatusCode.OK);
            var content = HttpContentFactory.Multipart()
                .AddField("title", "Invoice")
                .AddJson("meta", new { Pages = 3 })
                .AddFile("file", path)
                .AddFile("thumb", [1, 2, 3], "thumb.png")
                .Build();

            await Requests.Wrapper(handler).SendAsync(Post(content));

            var body = handler.Bodies.Single()!;
            Assert.Equal("multipart/form-data", handler.Requests.Single().Content!.Headers.ContentType!.MediaType);
            Assert.Contains("name=title", body);
            Assert.Contains("Invoice", body);
            Assert.Contains("""{"Pages":3}""", body);
            Assert.Contains($"filename={Path.GetFileName(path)}", body);
            Assert.Contains("Content-Type: application/pdf", body);
            Assert.Contains("%PDF-fake", body);
            Assert.Contains("filename=thumb.png", body);
            Assert.Contains("Content-Type: image/png", body);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Multipart_from_file_path_can_be_sent_twice()
    {
        var path = Path.Combine(Path.GetTempPath(), $"smarthttp-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(path, "hello");
        try
        {
            var handler = StubHandler.Returning(HttpStatusCode.OK);
            var request = Post(HttpContentFactory.Multipart().AddFile("file", path).Build());

            // The file is read into memory, so it can be deleted before sending and re-sent.
            File.Delete(path);
            await Requests.Wrapper(handler).SendAsync(request);
            await Requests.Wrapper(handler).SendAsync(request);

            Assert.All(handler.Bodies, b => Assert.Contains("hello", b));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Multipart_from_stream()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        using var stream = new MemoryStream("streamed"u8.ToArray());

        await Requests.Wrapper(handler).SendAsync(Post(HttpContentFactory.Multipart().AddFile("file", stream, "data.csv").Build()));

        var body = handler.Bodies.Single()!;
        Assert.Contains("streamed", body);
        Assert.Contains("Content-Type: text/csv", body);
    }

    [Fact]
    public async Task Text_and_binary_bodies()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);

        await Requests.Wrapper(handler).SendAsync(Post(HttpContentFactory.Text("<a/>", "application/xml")));
        await Requests.Wrapper(handler).SendAsync(Post(HttpContentFactory.Binary([65, 66])));

        Assert.Equal("application/xml", handler.Requests[0].Content!.Headers.ContentType!.MediaType);
        Assert.Equal("<a/>", handler.Bodies[0]);
        Assert.Equal("application/octet-stream", handler.Requests[1].Content!.Headers.ContentType!.MediaType);
        Assert.Equal("AB", handler.Bodies[1]);
    }

    [Fact]
    public void Unknown_extension_falls_back_to_octet_stream()
    {
        var content = HttpContentFactory.Multipart().AddFile("f", [1], "data.xyz").Build();

        Assert.Equal("application/octet-stream", content.Single().Headers.ContentType!.MediaType);
    }
}
