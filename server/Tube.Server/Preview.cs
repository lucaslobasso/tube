using System.Text.RegularExpressions;
using Transit;

namespace Tube.Server;

/// <summary>Samsung Smart Hub Preview (transit-ui TransitPreview): "Jump back in" + "Your playlists" tiles for the TV home bar.</summary>
public static partial class Preview
{
    public const int MaxTiles = 20, MaxRecent = 12, ImagePx = 300;

    /// <summary>The 1by1 art for a Google image URL, 4by3 for YouTube's own thumbnails (480x360 hqdefault).</summary>
    static string RatioOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.EndsWith("ytimg.com", StringComparison.OrdinalIgnoreCase)
            ? TransitPreviewRatio.Standard : TransitPreviewRatio.Square;

    [GeneratedRegex(@"=s\d+(-[^/=]*)?$")] private static partial Regex ChannelSize();
    [GeneratedRegex(@"/(default|mqdefault|sddefault|maxresdefault)\.jpg")] private static partial Regex YtSize();

    /// <summary>The upstream URL asked for the tile size: googleusercontent "=wN-hN", channel "=sN", ytimg hqdefault.</summary>
    public static string Sized(string url)
    {
        if (url.Contains("googleusercontent.com", StringComparison.Ordinal) || url.Contains("ggpht.com", StringComparison.Ordinal))
        {
            var r = Parse.SizeThumb(url, ImagePx);
            return ChannelSize().Replace(r, "=s" + ImagePx + "-c");
        }
        return YtSize().Replace(url, "/hqdefault.jpg");
    }

    static bool Tile(TransitPreviewBuilder p, HttpContext ctx, string kind, string id, string title, string? subtitle, string image)
    {
        if (p.Count >= MaxTiles || image.Length == 0 || !Images.Allowed(image, out _)) return false;
        var sized = Sized(image);
        if (!Images.Allowed(sized, out _)) return false;
        return p.Tile(title, TransitPreview.Url(ctx, "/tv/preview/img?u=" + Uri.EscapeDataString(sized)),
            TransitPreviewBuilder.Action("play", id, ("kind", kind)), subtitle, RatioOf(image), playable: true);
    }

    /// <summary>Collections first (what you were listening to), then single tracks, each newest first.</summary>
    public static RecentEntry[] Order(RecentEntry[] recent) =>
        [.. recent.Where(e => e.Kind != "track"), .. recent.Where(e => e.Kind == "track")];

    public static async Task<TransitPreview> Build(HttpContext ctx, RecentStore recent, YouTubeData yt)
    {
        var user = TransitAuth.CurrentUser(ctx);
        // The device key (the TV's own fetch) sees everybody's recent plays; a signed-in user only their own.
        var entries = recent.List(user == "device" ? null : RecentStore.Bucket(user));
        var p = new TransitPreviewBuilder().Section("Jump back in");
        var added = 0;
        foreach (var e in Order(entries))
        {
            if (added >= MaxRecent) break;
            if (Tile(p, ctx, e.Kind, e.Id, e.Title, e.Subtitle, e.Image)) added++;
        }
        p.Section("Your playlists");
        if (yt.Auth.SignedIn)
        {
            try
            {
                var lib = await yt.Library();
                foreach (var c in lib.Playlists)
                    if (p.Count < MaxTiles) Tile(p, ctx, "playlist", YouTubeData.Bare(c.Id), c.Title, c.Subtitle, c.Thumb);
            }
            catch (Exception ex) when (ex is UpstreamException or GoogleException or HttpRequestException or TaskCanceledException or AccountException or QuotaException)
            { /* keep what we have */ }
        }
        return p.Build(DateTimeOffset.UtcNow, TimeSpan.FromHours(6));
    }
}
