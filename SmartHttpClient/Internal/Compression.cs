using System.IO.Compression;
using System.Net;

namespace SmartHttpClient.Internal;

/// <summary>
/// Opt-in response compression (<see cref="SmartHttpClientOptions.EnableCompression"/>), done per request so it
/// works with any client, named or not, without changing the app's shared handlers.
/// </summary>
internal static class Compression
{
    private static readonly string[] _encodings = ["gzip", "deflate", "br"];

    /// <summary>
    /// Asks the server for a compressed response. Browsers (Blazor WebAssembly) compress and decompress by themselves
    /// and do not allow this header, so nothing is done there.
    /// </summary>
    internal static void RequestCompression(HttpRequestMessage request)
    {
        if (OperatingSystem.IsBrowser() || request.Headers.AcceptEncoding.Count > 0)
        {
            return;
        }

        foreach (var encoding in _encodings)
        {
            request.Headers.AcceptEncoding.ParseAdd(encoding);
        }
    }

    /// <summary>
    /// Replaces a compressed response body with one that decompresses as it is read, and removes the
    /// Content-Encoding header, the same way HttpClientHandler.AutomaticDecompression does. Bodies that a handler
    /// already decompressed have no Content-Encoding and are left alone.
    /// </summary>
    internal static void DecompressResponse(HttpResponseMessage response)
    {
        if (OperatingSystem.IsBrowser())
        {
            return;
        }

        var original = response.Content;
        var contentEncoding = original.Headers.ContentEncoding;

        if (contentEncoding.Count != 1)
        {
            return;
        }

        var encoding = contentEncoding.First().Trim().ToLowerInvariant();

        if (Array.IndexOf(_encodings, encoding) < 0)
        {
            return;
        }

        var decompressed = new DecompressedContent(original, encoding);

        foreach (var header in original.Headers)
        {
            if (!header.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase)
                && !header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                decompressed.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        response.Content = decompressed;
    }

    private sealed class DecompressedContent(HttpContent compressed, string encoding) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => await SerializeToStreamAsync(stream, context, CancellationToken.None).ConfigureAwait(false);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            await using var decompressing = await CreateContentReadStreamAsync(cancellationToken).ConfigureAwait(false);
            await decompressing.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
        }

        protected override Task<Stream> CreateContentReadStreamAsync() => CreateContentReadStreamAsync(CancellationToken.None);

        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
        {
            var source = await compressed.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

            return encoding switch
            {
                "gzip" => new GZipStream(source, CompressionMode.Decompress),
                // HTTP "deflate" is zlib-wrapped deflate.
                "deflate" => new ZLibStream(source, CompressionMode.Decompress),
                _ => new BrotliStream(source, CompressionMode.Decompress)
            };
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                compressed.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
