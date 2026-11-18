namespace Tunebox.Server;

public sealed record Image(byte[] Bytes, string ContentType);

/// <summary>
/// Album art through the server. Browsers fetching a page full of tiles straight from Google's
/// image CDN get part of the burst refused; the server's requests are not, and the TV then loads
/// every image from one LAN address. Only Google/YouTube image hosts are fetched.
/// </summary>
public sealed class Images(HttpClient http)
{
    const int MaxBytes = 3 * 1024 * 1024;
    readonly TtlCache<Image> cache = new(800);
    readonly SemaphoreSlim slots = new(8);

    internal static bool Allowed(string url, out Uri uri)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out uri!) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort) return false;
        var h = uri.Host;
        return h.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase)
            || h.EndsWith(".ggpht.com", StringComparison.OrdinalIgnoreCase)
            || h.Equals("i.ytimg.com", StringComparison.OrdinalIgnoreCase)
            || h.EndsWith(".ytimg.com", StringComparison.OrdinalIgnoreCase)
            // Generated mix artwork, and the default artist avatar.
            || (h.Equals("music.youtube.com", StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath.StartsWith("/image/", StringComparison.Ordinal))
            || (h.Equals("www.gstatic.com", StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath.StartsWith("/youtube/", StringComparison.Ordinal));
    }

    public Task<Image> Get(Uri uri) => cache.Get(uri.AbsoluteUri, async () =>
    {
        await slots.WaitAsync();
        try
        {
            using var res = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            if (!res.IsSuccessStatusCode) throw new UpstreamException($"image host answered {(int)res.StatusCode}");
            var type = res.Content.Headers.ContentType?.MediaType ?? "";
            if (!type.StartsWith("image/", StringComparison.Ordinal)) throw new UpstreamException("not an image");
            if (res.Content.Headers.ContentLength > MaxBytes) throw new UpstreamException("image too large");
            await using var s = await res.Content.ReadAsStreamAsync();
            using var ms = new MemoryStream();
            var buf = new byte[64 * 1024];
            int n;
            while ((n = await s.ReadAsync(buf)) > 0)
            {
                if (ms.Length + n > MaxBytes) throw new UpstreamException("image too large");
                ms.Write(buf, 0, n);
            }
            return new Image(ms.ToArray(), type);
        }
        finally { slots.Release(); }
    }, _ => TimeSpan.FromHours(12));
}
