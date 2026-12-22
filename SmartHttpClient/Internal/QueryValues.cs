using SmartHttpClient.Enum;
using SmartHttpClient.Helpers;

using System.Diagnostics.CodeAnalysis;

namespace SmartHttpClient.Internal;

/// <summary>
/// Reads <see cref="HTTPClientRequest.EndpointParams"/> and <see cref="HTTPClientRequest.PathParameters"/>.
/// </summary>
internal static class QueryValues
{
    /// <summary>
    /// Reads an object or dictionary into name/value pairs. Dictionaries need no reflection and are safe in trimmed
    /// and Native AOT apps; objects are read with reflection.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026:RequiresUnreferencedCode",
        Justification = "EndpointParams and PathParameters are typed as object so that anonymous objects keep working. " +
                        "Their documentation tells trimmed and Native AOT apps to pass a dictionary, which is read without reflection.")]
    internal static Dictionary<string, string> Read(object item, QueryStringFormat format)
        => StringQuery.TryReadDictionary(item, format, out var result)
            ? result
            : StringQuery.QueryParams(item, format);
}

/// <summary>
/// Fills "{name}" placeholders in a URL, like Postman's path variables.
/// </summary>
internal static class PathTemplate
{
    /// <summary>
    /// Replaces each "{name}" (case-insensitive) with its URL-escaped value.
    /// </summary>
    /// <exception cref="ArgumentException">A placeholder has no value.</exception>
    internal static string Fill(string template, IReadOnlyDictionary<string, string> values)
    {
        var lookup = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
        var result = new System.Text.StringBuilder(template.Length);
        int position = 0;

        while (position < template.Length)
        {
            int open = template.IndexOf('{', position);
            int close = open < 0 ? -1 : template.IndexOf('}', open + 1);

            if (open < 0 || close < 0)
            {
                result.Append(template, position, template.Length - position);
                break;
            }

            result.Append(template, position, open - position);

            var name = template.Substring(open + 1, close - open - 1);

            if (!lookup.TryGetValue(name, out var value))
            {
                throw new ArgumentException(
                    $"The URL '{template}' has a placeholder '{{{name}}}' but PathParameters has no value for '{name}'.",
                    nameof(HTTPClientRequest.PathParameters));
            }

            result.Append(Uri.EscapeDataString(value));
            position = close + 1;
        }

        return result.ToString();
    }
}
