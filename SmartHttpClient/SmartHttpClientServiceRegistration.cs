using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace SmartHttpClient;

/// <summary>
/// Extension methods for registering SmartHttpClient services.
/// </summary>
public static class SmartHttpClientServiceRegistration
{
    /// <summary>
    /// Registers <see cref="IHttpClientFactory"/> and <see cref="IHTTPClientWrapper"/> with the service collection.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddSmartHttpClientServices(this IServiceCollection services)
    {
        services.AddHttpClient();
        services.AddTransient<IHTTPClientWrapper, HTTPClientWrapper>();
        return services;
    }

    /// <summary>
    /// Registers <see cref="IHttpClientFactory"/> and <see cref="IHTTPClientWrapper"/> with settings that apply to
    /// every request, such as JSON settings.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Configures the settings.</param>
    /// <returns>The same service collection, for chaining.</returns>
    /// <example>
    /// <code>
    /// builder.Services.AddSmartHttpClientServices(options =>
    ///     options.JsonSerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web));
    /// </code>
    /// </example>
    public static IServiceCollection AddSmartHttpClientServices(this IServiceCollection services, Action<SmartHttpClientOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        services.Configure(configure);
        return services.AddSmartHttpClientServices();
    }

    /// <summary>
    /// Registers a named client, like a Postman environment with a base URL, and the SmartHttpClient services.
    /// Requests use it by setting <see cref="HTTPClientRequest.ClientName"/> (or
    /// <see cref="SmartHttpClientOptions.DefaultClientName"/>) and can then use relative URLs.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="name">The client name.</param>
    /// <param name="configureClient">Configures the client: base address, default headers, timeout.</param>
    /// <returns>The client builder, to add handlers such as retries.</returns>
    /// <example>
    /// <code>
    /// builder.Services.AddSmartHttpClient("github", client =>
    /// {
    ///     client.BaseAddress = new Uri("https://api.github.com/");
    ///     client.DefaultRequestHeaders.UserAgent.ParseAdd("my-app");
    /// })
    /// .AddStandardResilienceHandler();   // retries, from the Microsoft.Extensions.Http.Resilience package
    ///
    /// var repo = await http.SendAsync&lt;Repo&gt;(new HTTPClientRequest
    /// {
    ///     ClientName = "github",
    ///     BaseUri = new Uri("repos/{owner}/{repo}", UriKind.Relative),
    ///     PathParameters = new { Owner = "dotnet", Repo = "runtime" },
    ///     Method = HttpMethod.Get
    /// });
    /// </code>
    /// </example>
    public static IHttpClientBuilder AddSmartHttpClient(this IServiceCollection services, string name, Action<HttpClient> configureClient)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(configureClient);

        services.TryAddTransient<IHTTPClientWrapper, HTTPClientWrapper>();
        return services.AddHttpClient(name, configureClient);
    }
}
