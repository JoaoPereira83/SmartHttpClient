namespace SmartHttpClient.Enum;

/// <summary>
/// Represents the authentication methods for the HTTP client.
/// </summary>
public enum AuthenticationMethod
{
    /// <summary>No authentication.</summary>
    None,
    /// <summary>HTTP Basic authentication using Username and Password.</summary>
    Basic,
    /// <summary>Bearer token authentication using AccessToken.</summary>
    Bearer,
    /// <summary>API key sent in the Authorization header with the "ApiKey" scheme.</summary>
    ApiKey

}