using Microsoft.Extensions.DependencyInjection;

namespace SmartHttpClient;

public static class SmartHttpClientServiceRegistration
{
    public static IServiceCollection AddSmartHttpClientServices(this IServiceCollection services)
    {     
        services.AddHttpClient();
        services.AddTransient<IHTTPClientWrapper, HTTPClientWrapper>();
        return services;
    }
}
