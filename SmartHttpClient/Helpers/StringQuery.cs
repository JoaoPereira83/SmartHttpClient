using SmartHttpClient.Enum;

using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;

namespace SmartHttpClient.Helpers;

/// <summary>
/// Converts objects into query string parameters.
/// </summary>
public static class StringQuery
{
    internal const string ReflectionMessage =
        "Reads the object's public properties with reflection, which trimming may remove. " +
        "In trimmed or Native AOT apps (e.g. Blazor WebAssembly), pass a Dictionary<string, string> or Dictionary<string, object?> instead.";

    /// <summary>
    /// Converts the properties of the specified object into a dictionary of query parameters.
    /// </summary>
    /// <remarks>
    /// Property names are converted to camelCase. Dictionaries are also accepted; their keys are used as-is.
    /// Null and empty values are left out. Values are formatted with the current culture.
    /// </remarks>
    /// <typeparam name="T">The type of the object.</typeparam>
    /// <param name="TItem">The object or dictionary to convert.</param>
    /// <returns>A dictionary of query parameters.</returns>
    /// <exception cref="ArgumentNullException">Thrown when the provided object is null.</exception>
    [RequiresUnreferencedCode(ReflectionMessage)]
    public static Dictionary<string, string>? QueryParams<T>(this T TItem) where T : class
        => QueryParams(TItem, QueryStringFormat.CurrentCulture);

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Converts an object or dictionary into query parameters using the given value format.
    /// </summary>
    [RequiresUnreferencedCode(ReflectionMessage)]
    internal static Dictionary<string, string> QueryParams(object item, QueryStringFormat format)
    {
        ArgumentNullException.ThrowIfNull(item, "TItem");

        if (TryReadDictionary(item, format, out var fromDictionary))
        {
            return fromDictionary;
        }

        var pairs = item.GetType()
            .GetProperties(BindingFlags.Instance | BindingFlags.Public)
            // Indexers (e.g. this[int]) cannot be read without arguments.
            .Where(prop => prop.CanRead && prop.GetIndexParameters().Length == 0)
            .Select(prop => (prop.Name.FirstCharToLowerCase(), prop.GetValue(item, null)));

        return ToDictionary(pairs, format);
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Reads a dictionary into query parameters without reflection. Returns false when the item is not a dictionary.
    /// </summary>
    internal static bool TryReadDictionary(object item, QueryStringFormat format, [NotNullWhen(true)] out Dictionary<string, string>? result)
    {
        IEnumerable<(string Key, object? Value)>? pairs = item switch
        {
            IEnumerable<KeyValuePair<string, string>> stringPairs => stringPairs.Select(p => (p.Key, (object?)p.Value)),
            IEnumerable<KeyValuePair<string, object?>> objectPairs => objectPairs.Select(p => (p.Key, p.Value)),
            IDictionary dictionary => ReadDictionary(dictionary),
            _ => null
        };

        result = pairs is null ? null : ToDictionary(pairs, format);
        return result is not null;
    }

    // ----------------------------------------------------------------------------------------

    private static Dictionary<string, string> ToDictionary(IEnumerable<(string Key, object? Value)> pairs, QueryStringFormat format)
    {
        var result = new Dictionary<string, string>();

        foreach (var (key, value) in pairs)
        {
            var text = FormatValue(value, format);

            if (!string.IsNullOrEmpty(text))
            {
                result[key] = text;
            }
        }

        return result;
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Reads any non-generic dictionary. IDictionary's own enumerator always yields DictionaryEntry,
    /// whereas a generic dictionary's IEnumerable yields KeyValuePair.
    /// </summary>
    private static List<(string Key, object? Value)> ReadDictionary(IDictionary dictionary)
    {
        var pairs = new List<(string, object?)>(dictionary.Count);
        var enumerator = dictionary.GetEnumerator();

        while (enumerator.MoveNext())
        {
            pairs.Add((Convert.ToString(enumerator.Key, CultureInfo.InvariantCulture) ?? string.Empty, enumerator.Value));
        }

        return pairs;
    }

    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Formats a single query value.
    /// </summary>
    private static string? FormatValue(object? value, QueryStringFormat format)
    {
        if (format == QueryStringFormat.CurrentCulture)
        {
            return Convert.ToString(value);
        }

        return value switch
        {
            null => null,
            bool b => b ? "true" : "false",
            DateTime dt => dt.ToString(dt.TimeOfDay == TimeSpan.Zero && dt.Kind == DateTimeKind.Unspecified
                ? "yyyy-MM-dd"
                : "O", CultureInfo.InvariantCulture),
            DateTimeOffset dto => dto.ToString("O", CultureInfo.InvariantCulture),
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeOnly t => t.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString()
        };
    }
}
