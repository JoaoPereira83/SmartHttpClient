# **SmartHttpClient**

**SmartHttpClient** is a powerful library for .NET that simplifies working with `HttpClient` by abstracting away repetitive tasks such as managing client instances, handling JSON serialization/deserialization, configuring headers, authentication, timeouts, and endpoint parameters. 

Version **1.1.1** targets **.NET 8, 9, 10 and 11**. It works like Postman in C#: send a request, and get back typed data or the full response (status, headers, body, timing), with streaming for AI services, retries, file uploads and a fake for unit tests.

With **SmartHttpClient**, developers no longer need to manually handle JSON (it does it automatically for you). The library is flexible and supports both strongly typed (`T`) and non-typed requests.

```bash
dotnet add package SmartHttpClient
```

---

## What’s New in v1.1.1

No breaking changes: code written against 1.0.8 compiles and runs unchanged.

- **Postman-style results with `SendForResultAsync<T>()`.** Returns status code, headers, raw body, timing and your typed data, and never throws for 4xx/5xx responses or for bodies that are not the type you asked for:
  ```csharp
  var result = await _httpClientWrapper.SendForResultAsync<Person>(request);

  if (result.IsSuccess)
  {
      Person person = result.Data!;
  }
  else if (result.StatusCode == HttpStatusCode.UnprocessableEntity)
  {
      Console.WriteLine(result.ErrorMessage);          // "Must be over 18"
      result.TryReadContentAs<MyValidationError>(out var details);
  }
  else if (result.DeserializationError is not null)
  {
      // 2xx, but the body was not a Person (HTML page, wrong JSON, etc.)
      Console.WriteLine(result.DeserializationError);
  }

  // Always available: result.StatusCode, result.RawContent, result.ContentType,
  // result.Headers, result.Elapsed, result.ContentLength (size in bytes). Or call result.EnsureSuccess() to get the data or throw.

  // What was actually sent (credentials hidden, e.g. "Bearer ***"):
  // result.RequestMethod, result.RequestUri, result.RequestHeaders
  ```
  Timeouts and network failures still throw, because there is no response to return. JSON properties your type does not have are ignored; mark required properties with `[JsonRequired]` to have a body of the wrong shape reported in `DeserializationError`.
- **Dictionaries as query parameters.** `EndpointParams` now accepts a dictionary as well as an object (previously a dictionary threw an exception):
  ```csharp
  EndpointParams = new Dictionary<string, string> { ["page"] = "2", ["sort"] = "name" }
  ```
- **Culture-safe query strings (opt-in).** By default values are still formatted with the machine's culture, so existing URLs do not change. Set `QueryStringFormat.Invariant` to get the same URL on every machine: dates as ISO 8601, `1.5` rather than `1,5`, and `true` rather than `True`:
  ```csharp
  var request = new HTTPClientRequest
  {
      BaseUri = new Uri("https://api.example.com/orders"),
      Method = HttpMethod.Get,
      EndpointParams = new { From = new DateOnly(2026, 12, 22), MinTotal = 1.5m },
      QueryStringFormat = QueryStringFormat.Invariant   // ?from=2026-12-22&minTotal=1.5
  };
  ```
- **JSON settings (opt-in).** Send camelCase JSON, enums as strings, or anything `System.Text.Json` supports. Set them once for every request, or per request. The default is unchanged:
  ```csharp
  builder.Services.AddSmartHttpClientServices(options =>
      options.JsonSerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
      {
          Converters = { new JsonStringEnumConverter() }
      });

  // Or for one request only:
  var request = new HTTPClientRequest { ..., JsonSerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web) };
  ```
- **API key in a header or the query string (opt-in).** Like Postman's "Add to: Header / Query Params". Without these settings the key is still sent as `Authorization: ApiKey {key}`:
  ```csharp
  Authenticator = new Authenticator
  {
      Auth = AuthenticationMethod.ApiKey,
      ApiKey = "your-key",
      ApiKeyHeaderName = "X-Api-Key",          // and/or
      ApiKeyQueryParameterName = "api_key"
  }
  ```
  The key is hidden (`***`) in `HttpResult.RequestHeaders` and `HttpResult.RequestUri`.
- **Form, file upload, text and binary bodies** with `HttpContentFactory`, like Postman's body tabs:
  ```csharp
  // form-data with files
  HttpContent = HttpContentFactory.Multipart()
      .AddField("title", "Invoice")
      .AddJson("meta", new { Pages = 3 })
      .AddFile("file", @"C:\invoices\march.pdf")     // content type guessed from the extension
      .Build();

  // x-www-form-urlencoded (e.g. OAuth token requests)
  HttpContent = HttpContentFactory.FormUrlEncoded(new { grant_type = "client_credentials", scope = "read" });

  // raw text / XML, and binary
  HttpContent = HttpContentFactory.Text("<order/>", "application/xml");
  HttpContent = HttpContentFactory.Binary(bytes, "image/png");
  ```
- **Streaming AI answers (Server-Sent Events).** OpenAI, Anthropic Claude, Google Gemini and most AI services stream their answers word by word as Server-Sent Events. `SendForEventsAsync<T>` reads each event as it arrives, built on Microsoft's own parser:
  ```csharp
  var request = new HTTPClientRequest
  {
      BaseUri = new Uri("https://api.openai.com/v1/chat/completions"),
      Method = HttpMethod.Post,
      Authenticator = new Authenticator { Auth = AuthenticationMethod.Bearer, AccessToken = apiKey },
      RequestBody = new { model = "gpt-4o", stream = true, messages = new[] { new { role = "user", content = "Hi" } } }
  };

  await foreach (var chunk in _httpClientWrapper.SendForEventsAsync<ChatChunk>(request, cancellationToken))
  {
      Console.Write(chunk.Data?.Choices[0].Delta.Content);   // appears word by word
  }
  ```
  - The stream ends when the server closes it or at OpenAI's `[DONE]` marker.
  - `EventType` tells events apart (e.g. Claude's `content_block_delta`), and `TryReadDataAs<TOther>()` reads events with different shapes. Use `T = JsonElement` or `string` to handle every shape yourself.
  - An event that cannot be read is still returned, with `DeserializationError` set, so one odd event never ends the stream.
  - A 4xx/5xx response throws `ApiException` before any event is read, with the server's message and `RetryAfter`.
- **Streaming JSON lists.** `SendForItemsAsync<T>` returns each item as soon as it arrives instead of waiting for the whole list. It reads JSON arrays and newline-delimited JSON (NDJSON / JSON Lines, used by Ollama and bulk exports). Memory stays flat however long the list is, and in our benchmark a 10,000-item list was processed 43% faster:
  ```csharp
  await foreach (var order in _httpClientWrapper.SendForItemsAsync<Order>(request, cancellationToken))
  {
      await ProcessAsync(order);
  }
  ```
- **Rate limits.** `HttpResult<T>` has `RetryAfter`, `RateLimitRemaining` and `RateLimitLimit`, read from the `Retry-After` header and the common rate-limit headers (`RateLimit-*`, `X-RateLimit-*`, OpenAI's and Anthropic's). `ApiException.RetryAfter` gives the wait time when you use `SendAsync`:
  ```csharp
  catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
  {
      await Task.Delay(ex.RetryAfter ?? TimeSpan.FromSeconds(10));
  }
  ```
  With `AddStandardResilienceHandler()` (below), retries wait as long as the server asks automatically.
- **Faster downloads with compression.** Turn on `EnableCompression` to ask servers for gzip, deflate or Brotli responses and decompress them automatically. Typical JSON shrinks by 70-90%, so large responses arrive several times faster on slow connections. It is off by default, and in Blazor WebAssembly the browser already does this.
  ```csharp
  builder.Services.AddSmartHttpClientServices(options => options.EnableCompression = true);
  ```
- **HTTP/2 and HTTP/3.** Set `options.HttpVersion = HttpVersion.Version20` (or `Version30`) to send many requests over one connection at the same time instead of queueing them. If the server or platform doesn't support it, the request falls back to HTTP/1.1, so it is safe to turn on.
- **Less work per request.** `SendForResultAsync` now reads JSON straight from the response bytes and only builds `RawContent` text if you read it. Request bodies are serialized straight to bytes. Measured on a 1,000-item response, both use 28% less memory.
- **Named clients, base URLs and path variables (like Postman environments).** Register a client once, then use relative URLs with `{placeholders}`:
  ```csharp
  builder.Services.AddSmartHttpClient("github", client =>
  {
      client.BaseAddress = new Uri("https://api.github.com/");
      client.DefaultRequestHeaders.UserAgent.ParseAdd("my-app");
  });

  var repo = await _httpClientWrapper.SendAsync<Repo>(new HTTPClientRequest
  {
      ClientName = "github",
      BaseUri = new Uri("repos/{owner}/{repo}", UriKind.Relative),
      PathParameters = new { Owner = "dotnet", Repo = "runtime" },   // values are URL-escaped
      Method = HttpMethod.Get
  });
  ```
  Set `options.DefaultClientName` to use a named client for every request without setting `ClientName`.
- **Automatic retries.** `AddSmartHttpClient` returns the standard `IHttpClientBuilder`, so Microsoft's resilience package (`Microsoft.Extensions.Http.Resilience`) adds retries, circuit breaking and timeouts in one line. Request bodies are re-sent on each retry.
  ```csharp
  builder.Services.AddSmartHttpClient("api", c => c.BaseAddress = new Uri("https://api.example.com/"))
      .AddStandardResilienceHandler();
  ```
  For slow APIs, `.AddStandardHedgingHandler()` sends a second copy of a slow request and uses whichever answers first.
- **Request and response hooks (like Postman scripts).** Run code before every request or after every response, e.g. to add a correlation ID or log failures in one place:
  ```csharp
  builder.Services.AddSmartHttpClientServices(options =>
  {
      options.OnSendingRequest = (request, ct) =>
      {
          request.Headers.Add("X-Correlation-Id", Guid.NewGuid().ToString());
          return Task.CompletedTask;
      };
      options.OnResponseReceived = (response, ct) =>
      {
          if (!response.IsSuccessStatusCode)
              logger.LogWarning("{Url} returned {Status}", response.RequestMessage?.RequestUri, (int)response.StatusCode);
          return Task.CompletedTask;
      };
  });
  ```
- **Streaming large downloads.** `SendForStreamAsync` reads the body as a stream instead of loading it into memory, and gives you the file name and size (for progress bars):
  ```csharp
  await using var download = await _httpClientWrapper.SendForStreamAsync(request);
  await download.EnsureSuccessAsync();                     // throws ApiException for 4xx/5xx
  await download.SaveToFileAsync(Path.Combine(folder, download.FileName ?? "download.bin"));
  ```
- **Blazor WebAssembly, trimming and Native AOT.** The package is marked AOT-compatible and is checked in CI with a Native AOT app. In trimmed or AOT apps, give SmartHttpClient a source-generated JSON context, and use dictionaries for `EndpointParams`, `PathParameters` and forms (objects are read with reflection, which trimming can remove):
  ```csharp
  [JsonSerializable(typeof(Product))]
  [JsonSerializable(typeof(List<Product>))]
  internal partial class AppJson : JsonSerializerContext;

  builder.Services.AddSmartHttpClientServices(options =>
      options.JsonSerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web) { TypeInfoResolver = AppJson.Default });

  var request = new HTTPClientRequest
  {
      BaseUri = new Uri("https://api.example.com/products/{id}"),
      PathParameters = new Dictionary<string, object?> { ["id"] = 42 },
      EndpointParams = new Dictionary<string, string> { ["expand"] = "reviews" },
      Method = HttpMethod.Get
  };
  ```
  If an AOT app forgets the context, you get a clear error explaining what to add. Normal apps need no changes.
- **Unit testing without a server.** `FakeHttpClientWrapper` (namespace `SmartHttpClient.Testing`) is the real wrapper with the network replaced, so your tests exercise the same headers, errors and JSON handling as production:
  ```csharp
  var http = new FakeHttpClientWrapper();
  http.When(HttpMethod.Get, "/products/1").RespondJson(new Product { Id = 1, Name = "Pen" });
  http.When(HttpMethod.Post, "/products").Respond(HttpStatusCode.UnprocessableEntity,
      """{"errors":{"Price":["Must be positive"]}}""", "application/problem+json");
  http.When(HttpMethod.Get, "/slow").TimeOut();          // or .Throw(new HttpRequestException(...))

  var service = new ProductService(http);                 // any class that takes IHTTPClientWrapper
  // ... call your service ...

  Assert.Equal("/products", http.Requests[1].Uri.AbsolutePath);
  Assert.Contains("\"Price\"", http.Requests[1].Body);
  ```
  Requests with no matching setup fail with a message naming the method and URL.
- **Reusable requests.** A request with `HttpContent` can now be sent more than once, e.g. for a retry (previously the second send threw).
- **.NET 11 support.** Targets .NET 8 (LTS), .NET 9, .NET 10 (LTS) and .NET 11.
- **Cancellation support.** Every method has an overload that takes a `CancellationToken`:
  ```csharp
  var product = await _httpClientWrapper.SendAsync<Product>(request, cancellationToken);
  ```
- **You can now catch `ApiException` and `HttpTimeoutException`.** Previously every error was rethrown as a plain `Exception`, which lost the status code. Code that catches `Exception` keeps working.
  ```csharp
  try
  {
      var product = await _httpClientWrapper.SendAsync<Product>(request);
  }
  catch (HttpTimeoutException)
  {
      // The request took longer than request.Timeout
  }
  catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
  {
      // ex.Message is a readable error; ex.ResponseContent is the raw response body
  }
  ```
- **Timeouts are detected correctly** and raise `HttpTimeoutException`.
- **Headers are sent once.** Custom headers were previously sent twice. Content headers such as `Content-Type` now work.
- **Better JSON handling.** Media types such as `application/problem+json` are deserialized, and their error details are extracted into the exception message.
- **`ApiException.ResponseContent`** gives you the raw error body returned by the server.
- **IntelliSense and debugging.** XML documentation, symbols and Source Link are now included in the package.

---

## What’s New in v1.0.8

- Added `AddSmartHttpClientServices()` extension method for simplified dependency registration
- Updated framework support messaging (.NET 8+ including .NET 10)
- Documentation improvements

### Updated Framework Support
SmartHttpClient now officially supports **.NET 8 and above**, including **.NET 10**.

- Targets **.NET 8 (LTS)**, **.NET 9**, and **.NET 10 (LTS)**
- Fully compatible with the latest .NET runtime and tooling
- No breaking API changes introduced

This ensures SmartHttpClient remains future-proof while providing a stable foundation for modern .NET applications.


### Explicit Raw HTTP Access
A new method has been introduced to allow consumers to retrieve the raw `HttpResponseMessage` without any automatic handling:


```csharp
Task<HttpResponseMessage> SendAsyncRaw(HTTPClientRequest request);
```

---

## Supported Frameworks

SmartHttpClient targets:
- .NET 8 (LTS)
- .NET 9
- .NET 10 (LTS)
- .NET 11


---

## **Features**
- Simplifies `HttpClient` usage with a clean, testable API
- Automatically serializes request bodies and deserializes JSON responses
- Strongly-typed (`SendAsync<T>`), Postman-style full results (`SendForResultAsync<T>`) and raw (`SendAsyncRaw`) calls
- Streaming: Server-Sent Events for AI services (`SendForEventsAsync<T>`), JSON lists item by item (`SendForItemsAsync<T>`) and large downloads (`SendForStreamAsync`)
- Readable error messages, including `application/problem+json`, plus rate-limit and Retry-After details
- Authentication (Basic, Bearer, API key in a header or query string)
- Path variables, query parameters, forms and multipart file uploads
- Named clients with base URLs, retries through Microsoft's resilience package, and request/response hooks
- Optional compression and HTTP/2 or HTTP/3
- Works in Blazor WebAssembly, trimmed and Native AOT apps
- `FakeHttpClientWrapper` for unit tests without a server
- Designed for dependency injection and modern .NET applications

---


## **Setup**

### 1. **Register Services**
SmartHttpClient provides a convenient service registration extension to wire up all required dependencies with a single line.
Add the following services in your `Program.cs` file:

```csharp
builder.Services.AddSmartHttpClientServices();
```
---

## **Usage Examples**

### Product Service CRUD Operations

This service demonstrates how to perform CRUD (Create, Read, Update, Delete) operations using an `HTTPClientWrapper` with a strongly-typed `Product` class.

## Features

### 2. **Strongly-Typed Request (`T`)**
Leverage the generic `T` parameter to deserialize HTTP responses automatically into strongly-typed objects, such as the `Product` class.

---
### 3. **Dependency Injection Example**
To use SmartHttpClient, inject IHTTPClientWrapper into your services, controllers, or classes:
```csharp
public class ProductService(IHTTPClientWrapper httpClientWrapper)
{
    private readonly IHTTPClientWrapper _httpClientWrapper = httpClientWrapper;
}
```

## CRUD Operations

### 4. **Get a Single Product by ID**
Retrieve a specific product using its unique ID.  
**Example Use Case:** Fetch detailed information about a specific product.
```csharp
// Get a single product by ID
public async Task<Product> GetItemAsync(int id)
{
    var request = new HTTPClientRequest
    {
        BaseUri = new Uri("https://api.example.com/Product/{id}"),
        PathParameters = new { id },   // fills {id}
        Method = HttpMethod.Get,
        Authenticator = new Authenticator
        {
            AccessToken = "TOKEN-ABC1234",
            Auth = AuthenticationMethod.Bearer
        }
    };

    return await _httpClientWrapper.SendAsync<Product>(request);
}   

```

### 5. **Get a List of Products**
Fetch all available products in the system.  
**Example Use Case:** Display all products in a catalog or inventory list.
```csharp
    // Get a list of products
    public async Task<IEnumerable<Product>> GetItemsAsync()
    {
        var request = new HTTPClientRequest
        {
            BaseUri = new Uri("https://api.example.com/Product/GetItems"),
            Method = HttpMethod.Get,
            Authenticator = new Authenticator
            {
                AccessToken = "TOKEN-ABC1234",
                Auth = AuthenticationMethod.Bearer
            }
        };

        return await _httpClientWrapper.SendAsync<IEnumerable<Product>>(request);
    }

```

### 6. **Create a New Product**
Add a new product to the system.  
**Example Use Case:** Allow users to add new items to an inventory.

```csharp
   // Create a new product
    public async Task<Product> CreateItemAsync(Product product)
    {
        var request = new HTTPClientRequest
        {
            BaseUri = new Uri("https://api.example.com/Product"),
            Method = HttpMethod.Post,
            RequestBody = product,
            Authenticator = new Authenticator
            {
                AccessToken = "TOKEN-ABC1234",
                Auth = AuthenticationMethod.Bearer
            }
        };

        return await _httpClientWrapper.SendAsync<Product>(request);
    }

```

### 7. **Update an Existing Product**
Modify details of an existing product by its ID.  
**Example Use Case:** Update the price, name, or description of a product.

```csharp
   // Update an existing product
    public async Task<Product> UpdateItemAsync(Product product)
    {
        var request = new HTTPClientRequest
        {
            BaseUri = new Uri("https://api.example.com/Product"),
            Method = HttpMethod.Put,
            RequestBody = product,
            Authenticator = new Authenticator
            {
                AccessToken = "TOKEN-ABC1234",
                Auth = AuthenticationMethod.Bearer
            }
        };

        return await _httpClientWrapper.SendAsync<Product>(request);
    }

```

### 8. **Delete a Product by ID**
Remove a product from the system using its unique ID.  
**Example Use Case:** Remove discontinued or obsolete products.

```csharp
     // Delete a product by ID
    public async Task<bool> DeleteItemAsync(int id)
    {
        var request = new HTTPClientRequest
        {
            BaseUri = new Uri("https://api.example.com/Product/{id}"),
            PathParameters = new { id },   // fills {id}
            Method = HttpMethod.Delete,
            Authenticator = new Authenticator
            {
                AccessToken = "TOKEN-ABC1234",
                Auth = AuthenticationMethod.Bearer
            }
        };

        using var response = await _httpClientWrapper.SendAsyncRaw(request);
        return response.IsSuccessStatusCode;
    }

```
---

### 9. **Downloading a File**
To handle file downloads, use the HTTPClientWrapper to make a GET request and save the file content locally.


### 10. **File Response Class**
**Note:** `FileResponse` is provided by SmartHttpClient (namespace `SmartHttpClient.Models`) and is returned when the server sends a file (a `Content-Disposition` header).
```csharp
public class FileResponse
{
    public string FileName { get; set; }      // Name of the file
    public byte[] FileContent { get; set; }   // File content as a byte array
}
```
For large files, `SendForStreamAsync` (see What's New) avoids loading the whole file into memory.


### 11. **Downloading File**
**Example Use Case:** Download a file from a remote server and save it to the local filesystem.
```csharp
public async Task<FileResponse> DownloadFileAsync(int fileId)
{
    var request = new HTTPClientRequest
    {
        BaseUri = new Uri($"https://api.example.com/FileDownload/{fileId}"),
        Method = HttpMethod.Get,
        Authenticator = new Authenticator
        {
            AccessToken = _sessionUser.AccessToken,
            Auth = AuthenticationMethod.Bearer
        }
    };

    var response = await _httpClientWrapper.SendAsync<FileResponse>(request);

    // Save file locally
    if (response?.FileContent != null)
    {
        string filePath = Path.Combine("Downloads", response.FileName);
        await File.WriteAllBytesAsync(filePath, response.FileContent);
        Console.WriteLine($"File downloaded successfully to: {filePath}");
    }

    return response;
}
```
---

### 12. **Get Product with a Request**
This section demonstrates how to fetch products by passing additional parameters to the controller, such as filtering options or other product data.


### 13. **ProductRequest Class**
The ProductRequest class encapsulates all the parameters required for requesting product data from the API.
```csharp
public class ProductRequest
{  
    public required string Manufacture { get; init; }  
    public required string Model { get; init; }
    public required string Colour { get; init; }   
    public required decimal Price { get; init; }
    public required bool Imported { get; init; }
}

```

### 14. **Fetching Products with ProductRequest**
Here’s how you can use the ProductRequest class to pass parameters to the controller:
```csharp
public async Task<IEnumerable<Product>> GetProductAsync(ProductRequest productRequest)
{
    var request = new HTTPClientRequest
    {
        BaseUri = new Uri("https://api.example.com/Product/GetItems"),
        Method = HttpMethod.Get,
        EndpointParams = productRequest, // Pass ProductRequest as query parameters
        Authenticator = new Authenticator
        {
            AccessToken = _sessionUser.AccessToken,
            Auth = AuthenticationMethod.Bearer
        }
    };

    return await _httpClientWrapper.SendAsync<IEnumerable<Product>>(request);
}

```
---

## **Dependencies**
- **Microsoft.Extensions.Http** (10.0.1, or 11.0.1 on .NET 11)
- **System.Net.ServerSentEvents** (10.0.16, on .NET 8 and 9 only; it is built into .NET 10 and later)

---


## **License**
This project is licensed under the **MIT License**. See the [LICENSE](https://github.com/JoaoPereira83/SmartHttpClient/blob/master/License) file for details.

---

## **Why Use SmartHttpClient?**
With **SmartHttpClient**, you no longer need to:
- Create and manage `HttpClient` instances.
- Write repetitive boilerplate for JSON serialization/deserialization.
- Manually handle authentication and headers.

**SmartHttpClient** is built to save developers time and effort, making HTTP requests clean, efficient, and easy to manage.

---
