namespace SmartHttpClient.Enum;

/// <summary>
/// Controls how <see cref="HTTPClientRequest.EndpointParams"/> values are written into the query string.
/// </summary>
public enum QueryStringFormat
{
    /// <summary>
    /// Values are formatted with the machine's current culture, as in versions up to 1.0.8.
    /// For example, on a UK machine a date becomes "22/12/2026 09:00:00" and on a Portuguese machine 1.5 becomes "1,5".
    /// </summary>
    CurrentCulture = 0,

    /// <summary>
    /// Values are formatted the same way on every machine: dates as ISO 8601 ("2026-12-22T09:00:00.0000000",
    /// or "2026-12-22" for a date with no time), decimals with a dot ("1.5"), and booleans in lower case ("true").
    /// Recommended for new code.
    /// </summary>
    Invariant = 1
}
