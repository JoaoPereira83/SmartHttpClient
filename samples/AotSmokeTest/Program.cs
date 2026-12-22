// Exercises SmartHttpClient the way a trimmed / Native AOT app would: source-generated JSON,
// dictionaries for path and query parameters, and no reflection-based JSON at all.
// Exits with a non-zero code if anything is wrong, so CI fails.

using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

using SmartHttpClient;
using SmartHttpClient.Testing;

var failures = 0;
void Check(bool condition, string description)
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")}  {description}");
    if (!condition) failures++;
}

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { TypeInfoResolver = AppJson.Default };
var http = new FakeHttpClientWrapper(new SmartHttpClientOptions { JsonSerializerOptions = json }, new Uri("https://api.example.com/"));
http.When(HttpMethod.Get, "/people/7").RespondJson(new Person { Id = 7, Name = "Ana" }, options: json);
http.When(HttpMethod.Post, "/people").Respond(HttpStatusCode.UnprocessableEntity,
    """{"errors":{"age":["Must be over 18"]}}""", "application/problem+json");

var person = await http.SendAsync<Person>(new HTTPClientRequest
{
    BaseUri = new Uri("people/{id}", UriKind.Relative),
    PathParameters = new Dictionary<string, object?> { ["id"] = 7 },
    EndpointParams = new Dictionary<string, string> { ["expand"] = "all" },
    Method = HttpMethod.Get
});
Check(person.Name == "Ana", "SendAsync<T> deserializes with a source-generated context");
Check(http.Requests[0].Uri.AbsoluteUri == "https://api.example.com/people/7?expand=all", "path and query parameters from dictionaries");

var result = await http.SendForResultAsync<Person>(new HTTPClientRequest
{
    BaseUri = new Uri("people", UriKind.Relative),
    Method = HttpMethod.Post,
    RequestBody = new Person { Name = "Kid" }
});
Check(result.StatusCode == HttpStatusCode.UnprocessableEntity && result.ErrorMessage == "Must be over 18", "SendForResultAsync returns 422 with a readable error");
Check(http.Requests[1].Body == """{"id":0,"name":"Kid"}""", "RequestBody serialized with a source-generated context");

try
{
    var noContext = new FakeHttpClientWrapper();
    noContext.WhenAny().Respond(HttpStatusCode.OK, "{}", "application/json");
    await noContext.SendAsync<Person>(new HTTPClientRequest { BaseUri = new Uri("https://x.test/"), Method = HttpMethod.Get });
    Check(false, "missing context gives a clear error");
}
catch (InvalidOperationException ex)
{
    Check(ex.Message.Contains("JsonSerializerContext"), "missing context gives a clear error");
}

var ai = new FakeHttpClientWrapper(new SmartHttpClientOptions { JsonSerializerOptions = json });
ai.When(HttpMethod.Post, "/chat").Respond(HttpStatusCode.OK,
    "data: {\"id\":1,\"name\":\"Hel\"}\n\ndata: {\"id\":2,\"name\":\"lo\"}\n\ndata: [DONE]\n\n", "text/event-stream");
ai.When(HttpMethod.Get, "/people").Respond(HttpStatusCode.OK, "{\"id\":1}\n{\"id\":2}\n{\"id\":3}\n", "application/x-ndjson");

var words = new List<string?>();
await foreach (var chunk in ai.SendForEventsAsync<Person>(new HTTPClientRequest { BaseUri = new Uri("https://ai.example.com/chat"), Method = HttpMethod.Post }))
{
    words.Add(chunk.Data?.Name);
}
Check(string.Concat(words) == "Hello", "SendForEventsAsync streams Server-Sent Events");

var ids = new List<int>();
await foreach (var p in ai.SendForItemsAsync<Person>(new HTTPClientRequest { BaseUri = new Uri("https://ai.example.com/people"), Method = HttpMethod.Get }))
{
    ids.Add(p.Id);
}
Check(ids.SequenceEqual([1, 2, 3]), "SendForItemsAsync streams newline-delimited JSON");

return failures == 0 ? 0 : 1;

public sealed class Person
{
    public int Id { get; set; }
    public string? Name { get; set; }
}

[JsonSerializable(typeof(Person))]
internal partial class AppJson : JsonSerializerContext;
