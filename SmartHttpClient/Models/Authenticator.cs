using SmartHttpClient.Enum;

namespace SmartHttpClient.Models;

/// <summary>
/// Authentication details applied to a request.
/// </summary>
public class Authenticator
{
    /// <summary>
    /// Gets or sets the authentication details.
    /// </summary>
    public AuthenticationMethod Auth { get; set; }

    /// <summary>
    /// Gets or sets the access token.
    /// </summary>
    public string? AccessToken { get; set; }

    /// <summary>
    /// Gets or sets the username.
    /// </summary>
    public string? Username { get; set; }

    /// <summary>
    /// Gets or sets the password.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>
    /// Gets or sets the API key.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Gets or sets the name of the header to send <see cref="ApiKey"/> in, e.g. "X-Api-Key".
    /// Only used when <see cref="Auth"/> is <see cref="AuthenticationMethod.ApiKey"/>.
    /// When this and <see cref="ApiKeyQueryParameterName"/> are both null, the key is sent as
    /// "Authorization: ApiKey {key}", as in earlier versions.
    /// </summary>
    public string? ApiKeyHeaderName { get; set; }

    /// <summary>
    /// Gets or sets the name of the query string parameter to send <see cref="ApiKey"/> in, e.g. "api_key".
    /// Only used when <see cref="Auth"/> is <see cref="AuthenticationMethod.ApiKey"/>.
    /// Can be combined with <see cref="ApiKeyHeaderName"/> to send the key in both places.
    /// </summary>
    public string? ApiKeyQueryParameterName { get; set; }
}
