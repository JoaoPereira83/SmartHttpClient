using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace SmartHttpClient.Internal;

/// <summary>
/// A response body kept as the bytes received. The text (<see cref="Text"/>) is only built when something asks for
/// it, so reading UTF-8 JSON never makes a copy of the body as a string.
/// </summary>
internal sealed class ResponseBody
{
    private readonly byte[] _bytes;
    private readonly int _offset;
    private readonly Encoding _encoding;
    private readonly bool _isUtf8;
    private string? _text;

    internal ResponseBody(byte[] bytes, Encoding encoding)
    {
        _bytes = bytes;
        _encoding = encoding;
        _isUtf8 = encoding.CodePage is 65001 or 20127; // UTF-8, or ASCII, which is a subset of it.

        // Skip a byte order mark if present.
        var preamble = encoding.GetPreamble();
        _offset = preamble.Length > 0 && bytes.AsSpan().StartsWith(preamble) ? preamble.Length : 0;

        if (_isUtf8 && _offset == 0 && bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble))
        {
            _offset = Encoding.UTF8.Preamble.Length;
        }
    }

    private ReadOnlySpan<byte> Span => _bytes.AsSpan(_offset);

    /// <summary>
    /// Gets the body as text, decoded with the response's charset. Built once, on first use.
    /// </summary>
    internal string Text => _text ??= _encoding.GetString(_bytes, _offset, _bytes.Length - _offset);

    /// <summary>
    /// Gets a value indicating whether the body is empty or only whitespace.
    /// </summary>
    internal bool IsEmptyOrWhiteSpace => _isUtf8 ? FirstNonWhiteSpace() < 0 : string.IsNullOrWhiteSpace(Text);

    /// <summary>
    /// Gets a value indicating whether the body starts like a JSON object or array.
    /// </summary>
    internal bool LooksLikeJson
    {
        get
        {
            if (_isUtf8)
            {
                var first = FirstNonWhiteSpace();
                return first == '{' || first == '[';
            }

            var trimmed = Text.AsSpan().TrimStart();
            return trimmed.Length > 0 && (trimmed[0] == '{' || trimmed[0] == '[');
        }
    }

    /// <summary>
    /// Deserializes the body. UTF-8 bodies are read straight from the bytes.
    /// </summary>
    internal T? Deserialize<T>(JsonTypeInfo<T> typeInfo)
        => _isUtf8 ? JsonSerializer.Deserialize(Span, typeInfo) : JsonSerializer.Deserialize(Text, typeInfo);

    private int FirstNonWhiteSpace()
    {
        foreach (var b in Span)
        {
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                return b;
            }
        }

        return -1;
    }
}
