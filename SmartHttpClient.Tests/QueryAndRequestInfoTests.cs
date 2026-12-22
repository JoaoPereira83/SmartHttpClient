using System.Globalization;
using System.Net;

using SmartHttpClient.Enum;
using SmartHttpClient.Helpers;
using SmartHttpClient.Models;

namespace SmartHttpClient.Tests;

public class QueryStringTests
{
    private static async Task<string> SentUrl(object endpointParams, QueryStringFormat format = QueryStringFormat.CurrentCulture)
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var request = new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Get,
            EndpointParams = endpointParams,
            QueryStringFormat = format
        };

        await Requests.Wrapper(handler).SendAsync(request);

        return handler.Requests.Single().RequestUri!.Query;
    }

    private static T WithCulture<T>(string culture, Func<T> action)
    {
        var original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(culture);
        try
        {
            return action();
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    // ---- Dictionaries (previously crashed) -----------------------------------------------------

    [Fact]
    public async Task String_dictionary_is_used_as_query_parameters()
    {
        var query = await SentUrl(new Dictionary<string, string> { ["page"] = "2", ["Sort"] = "name desc" });

        Assert.Equal("?page=2&Sort=name%20desc", query);
    }

    [Fact]
    public async Task Object_dictionary_skips_null_values()
    {
        var query = await SentUrl(new Dictionary<string, object?> { ["page"] = 2, ["filter"] = null, ["active"] = true });

        Assert.Equal("?page=2&active=True", query);
    }

    [Fact]
    public async Task Non_string_keyed_dictionary_is_supported()
    {
        var query = await SentUrl(new Dictionary<string, int> { ["limit"] = 50 });

        Assert.Equal("?limit=50", query);
    }

    [Fact]
    public void Objects_with_indexers_do_not_crash()
    {
        var result = new WithIndexer { Name = "x" }.QueryParams();

        Assert.Equal(new Dictionary<string, string> { ["name"] = "x" }, result);
    }

    // ---- Culture: default is unchanged, Invariant is opt-in ------------------------------------

    [Fact]
    public void Default_format_still_uses_the_current_culture()
    {
        var value = WithCulture("pt-PT", () => new { Price = 1.5m }.QueryParams()!["price"]);

        Assert.Equal("1,5", value);
    }

    [Fact]
    public void Invariant_format_is_the_same_on_every_machine()
    {
        var item = new
        {
            Price = 1.5m,
            From = new DateTime(2026, 12, 22, 9, 30, 0, DateTimeKind.Utc),
            Day = new DateTime(2026, 12, 22),
            Date = new DateOnly(2026, 12, 22),
            At = new TimeOnly(9, 30),
            Offset = new DateTimeOffset(2026, 12, 22, 9, 30, 0, TimeSpan.FromHours(1)),
            Active = true,
            Status = AuthenticationMethod.Bearer
        };

        foreach (var culture in new[] { "en-GB", "pt-PT", "de-DE", "en-US" })
        {
            var result = WithCulture(culture, () => StringQuery.QueryParams(item, QueryStringFormat.Invariant));

            Assert.Equal("1.5", result["price"]);
            Assert.Equal("2026-12-22T09:30:00.0000000Z", result["from"]);
            Assert.Equal("2026-12-22", result["day"]);
            Assert.Equal("2026-12-22", result["date"]);
            Assert.Equal("09:30:00", result["at"]);
            Assert.Equal("2026-12-22T09:30:00.0000000+01:00", result["offset"]);
            Assert.Equal("true", result["active"]);
            Assert.Equal("Bearer", result["status"]);
        }
    }

    [Fact]
    public async Task Invariant_format_is_applied_to_the_sent_url()
    {
        var query = await WithCulture("pt-PT", () => SentUrl(new { Price = 1.5m }, QueryStringFormat.Invariant));

        Assert.Equal("?price=1.5", query);
    }

    private sealed class WithIndexer
    {
        public string? Name { get; set; }
        public string this[int index] => index.ToString();
    }
}

public class RequestInfoTests
{
    [Fact]
    public async Task Result_shows_the_request_that_was_sent()
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK, """{"id":1}""");
        var request = new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Post,
            EndpointParams = new { Page = 2 },
            RequestBody = new { Name = "x" },
            Headers = new Dictionary<string, string> { ["X-Tenant"] = "abc" }
        };

        var result = await Requests.Wrapper(handler).SendForResultAsync<Item>(request);

        Assert.Equal(HttpMethod.Post, result.RequestMethod);
        Assert.Equal("https://api.example.com/items?page=2", result.RequestUri!.AbsoluteUri);
        Assert.Equal(["abc"], result.RequestHeaders["x-tenant"]);
        Assert.Equal(["application/json"], result.RequestHeaders["Accept"]);
        Assert.Contains("application/json", result.RequestHeaders["Content-Type"].Single());
    }

    [Theory]
    [InlineData(AuthenticationMethod.Bearer, "Bearer ***")]
    [InlineData(AuthenticationMethod.Basic, "Basic ***")]
    [InlineData(AuthenticationMethod.ApiKey, "ApiKey ***")]
    public async Task Credentials_are_hidden_in_request_headers(AuthenticationMethod method, string expected)
    {
        var handler = StubHandler.Returning(HttpStatusCode.OK);
        var request = new HTTPClientRequest
        {
            BaseUri = Requests.Url,
            Method = HttpMethod.Get,
            Authenticator = new Authenticator { Auth = method, AccessToken = "secret", ApiKey = "secret", Username = "u", Password = "secret" }
        };

        var result = await Requests.Wrapper(handler).SendForResultAsync<Item>(request);

        Assert.Equal([expected], result.RequestHeaders["Authorization"]);
        // The real header still went to the server.
        Assert.NotEqual(expected, handler.Requests.Single().Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task Error_results_also_show_the_request()
    {
        var handler = StubHandler.Returning(HttpStatusCode.UnprocessableEntity, "bad", "text/plain");

        var result = await Requests.Wrapper(handler).SendForResultAsync<Item>(Requests.Get());

        Assert.Equal(HttpMethod.Get, result.RequestMethod);
        Assert.Equal(Requests.Url, result.RequestUri);
    }
}
