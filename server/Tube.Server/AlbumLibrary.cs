using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Tube.Server;

/// <summary>
/// Saved albums ("Save to library" in YouTube Music). The YouTube Data API has no albums, so this is the one
/// place that calls YouTube Music's internal API with the account's OAuth token. Since August 2025 the
/// WEB_REMIX client (the website) refuses OAuth tokens with HTTP 400; YouTube's TV client (TVHTML5) still
/// accepts them, with the same "youtube" scope and the user's own "TVs and Limited Input devices" client
/// (ytmusicapi issue #813, PR #1039, late 2026). Only three calls are used: browse FEmusic_liked_albums (the
/// saved albums, as OLAK... audio playlists), like/like and like/removelike on an album's audio playlist.
/// The TV client version is pinned (TUBE_TV_CLIENT_VERSION) and old versions get refused, so this can break
/// when YouTube moves on; every failure is an <see cref="UpstreamException"/> and the rest of the app works on.
/// </summary>
public sealed class AlbumLibrary(HttpClient http, GoogleAuth auth, Music music, Options opts, TimeProvider? clock = null)
{
    const string Base = "https://music.youtube.com/youtubei/v1/";
    const string UserAgent = "Mozilla/5.0 (ChromiumStylePlatform) Cobalt/Version";
    const int MaxAlbums = 200;
    static readonly TimeSpan ListTtl = TimeSpan.FromMinutes(5);
    static readonly TimeSpan EditReplay = TimeSpan.FromMinutes(5);

    readonly TtlCache<Saved[]> saved = new(4, clock);
    readonly TtlCache<string> browseIds = new(500, clock);
    readonly object gate = new();
    readonly Dictionary<string, (bool On, DateTimeOffset At)> edits = [];

    /// <summary>A saved album as the TV client lists it.</summary>
    internal sealed record Saved(string PlaylistId, string Title, string Artist, string Year, string Thumb);

    DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    string Key(string k) => auth.Generation + "|" + k;

    async Task<JsonDocument> Call(string endpoint, string fields, string query = "", CancellationToken ct = default)
    {
        var token = await auth.AccessToken(null, ct);
        var body = $"{{\"context\":{{\"client\":{{\"clientName\":\"TVHTML5\",\"clientVersion\":{Music.Quote(opts.TvClientVersion)},\"hl\":{Music.Quote(opts.Lang)}}}}},{fields}}}";
        for (var attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, Base + endpoint + "?prettyPrint=false" + query)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            req.Headers.TryAddWithoutValidation("Origin", "https://music.youtube.com");
            using var res = await http.SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (res.StatusCode == HttpStatusCode.Unauthorized)
            {
                // Same as the Data API: one forced refresh, then the token is really refused. Not marked expired:
                // the Data API is the judge of the sign-in, this call may be refused for its own reasons.
                if (attempt == 0) { token = await auth.AccessToken(token, ct); continue; }
                throw new UpstreamException("YouTube Music refused the sign-in for saved albums (401)");
            }
            if (!res.IsSuccessStatusCode)
                throw new UpstreamException($"YouTube Music answered {(int)res.StatusCode} to {endpoint} (saved albums use YouTube's TV client; see TUBE_TV_CLIENT_VERSION)");
            try { return JsonDocument.Parse(text.Length == 0 ? "{}" : text); }
            catch (JsonException) { throw new UpstreamException("YouTube Music sent unreadable JSON for " + endpoint); }
        }
    }

    // ---- parsing (TV layout: tvBrowseRenderer > tvSecondaryNavRenderer tabs > gridRenderer of tileRenderers) ----

    static string Text(JsonElement node)
    {
        var simple = node.At("simpleText").Str();
        if (simple.Length > 0) return simple;
        var content = node.At("content").Str();
        if (content.Length > 0) return content;
        var sb = new StringBuilder();
        foreach (var r in node.At("runs").Items()) sb.Append(r.At("text").Str());
        return sb.ToString();
    }

    /// <summary>The texts of each lineRenderer, without the "•" separators.</summary>
    static List<List<string>> Lines(JsonElement lines)
    {
        var all = new List<List<string>>();
        foreach (var line in lines.Items())
        {
            var texts = new List<string>();
            foreach (var item in line.At("lineRenderer", "items").Items())
            {
                var t = Text(item.At("lineItemRenderer", "text")).Trim();
                if (t.Length > 0 && t != "•") texts.Add(t);
            }
            all.Add(texts);
        }
        return all;
    }

    internal static Saved? Tile(JsonElement item)
    {
        var tile = item.At("tileRenderer");
        var browse = tile.At("onSelectCommand", "browseEndpoint", "browseId").Str();
        var id = YouTubeData.Bare(browse);
        if (!id.StartsWith("OLAK", StringComparison.Ordinal) || !Ids.Browse(id)) return null;
        var meta = tile.At("metadata", "tileMetadataRenderer");
        var lines = Lines(meta.At("lines"));
        var artist = lines.Count > 0 && lines[0].Count > 0 ? lines[0][0] : "";
        var year = lines.SelectMany(l => l).SelectMany(t => t.Split('•')).Select(t => t.Trim())
            .FirstOrDefault(t => t.Length == 4 && t.All(char.IsDigit)) ?? "";
        var thumb = "";
        foreach (var th in tile.At("header", "tileHeaderRenderer", "thumbnail", "thumbnails").Items())
            if (th.At("url").Str() is { Length: > 0 } u) thumb = u; // the last one is the largest
        if (thumb.StartsWith("//", StringComparison.Ordinal)) thumb = "https:" + thumb;
        return new Saved(id, Text(meta.At("title")), artist, year, thumb);
    }

    /// <summary>The selected tab's grid of a TV library page, and its continuation token.</summary>
    internal static (List<Saved> items, string? cont) LibraryPage(JsonElement root)
    {
        var grid = default(JsonElement);
        foreach (var tab in root.At("contents", "tvBrowseRenderer", "content", "tvSecondaryNavRenderer", "sections", 0, "tvSecondaryNavSectionRenderer", "tabs").Items())
            if (tab.At("tabRenderer", "selected").ValueKind == JsonValueKind.True)
                grid = tab.At("tabRenderer", "content", "tvSurfaceContentRenderer", "content", "gridRenderer");
        if (grid.ValueKind == JsonValueKind.Undefined) grid = root.At("continuationContents", "gridContinuation");
        var items = grid.At("items").Items().Select(Tile).OfType<Saved>().ToList();
        var cont = grid.At("continuations", 0, "nextContinuationData", "continuation").Str();
        return (items, cont.Length > 0 ? cont : null);
    }

    // ---- saved albums ------------------------------------------------------------------------------

    Task<Saved[]> SavedList() => saved.Get(Key("saved"), async () =>
    {
        const string fields = "\"browseId\":\"FEmusic_liked_albums\"";
        List<Saved> all;
        string? cont;
        using (var doc = await Call("browse", fields))
            (all, cont) = LibraryPage(doc.RootElement);
        for (var pages = 1; cont is not null && all.Count < MaxAlbums && pages < 10; pages++)
        {
            var c = Uri.EscapeDataString(cont);
            using var doc = await Call("browse", fields, $"&ctoken={c}&continuation={c}&type=next");
            var (more, next) = LibraryPage(doc.RootElement);
            if (more.Count == 0) break;
            all.AddRange(more);
            cont = next;
        }
        return all.DistinctBy(a => a.PlaylistId).Take(MaxAlbums).ToArray();
    }, _ => ListTtl);

    /// <summary>The saved OLAK ids, with Tube's own recent saves and removals applied (Google's list lags).</summary>
    async Task<(Saved[] list, HashSet<string> ids)> Current()
    {
        var list = await SavedList();
        var ids = list.Select(a => a.PlaylistId).ToHashSet();
        lock (gate)
        {
            foreach (var (id, e) in edits.ToList())
            {
                if (Now - e.At > EditReplay) { edits.Remove(id); continue; }
                if (e.On) ids.Add(id); else ids.Remove(id);
            }
        }
        return (list.Where(a => ids.Contains(a.PlaylistId)).ToArray(), ids);
    }

    /// <summary>
    /// The album page (MPREb...) of an audio playlist: the anonymous playlist page of OLAK... links every track
    /// to its album. Null when it cannot be told (the card then opens the audio playlist instead).
    /// </summary>
    async Task<string?> BrowseIdOf(string playlistId)
    {
        try
        {
            var id = await browseIds.Get(playlistId, async () =>
            {
                var page = await music.Collection("VL" + playlistId);
                return page.Tracks.Select(t => t.Album?.Id ?? "").FirstOrDefault(a => a.StartsWith("MPREb", StringComparison.Ordinal)) ?? "";
            }, id => id.Length > 0 ? TimeSpan.FromDays(7) : TimeSpan.FromMinutes(30));
            return id.Length > 0 ? id : null;
        }
        catch (Exception e) when (e is UpstreamException or HttpRequestException or TaskCanceledException) { return null; }
    }

    /// <summary>The saved albums as cards (album pages when known), newest saved first as YouTube lists them.</summary>
    public async Task<Card[]> Albums()
    {
        var (list, _) = await Current();
        using var slots = new SemaphoreSlim(6);
        return await Task.WhenAll(list.Select(async a =>
        {
            await slots.WaitAsync();
            try
            {
                var subtitle = string.Join(" • ", new[] { a.Artist, a.Year }.Where(s => s.Length > 0));
                return await BrowseIdOf(a.PlaylistId) is { } browse
                    ? new Card("album", browse, a.Title, subtitle, a.Thumb, null)
                    : new Card("playlist", a.PlaylistId, a.Title, subtitle, a.Thumb, null);
            }
            finally { slots.Release(); }
        }));
    }

    /// <summary>The audio playlist of an album page (MPREb...), from its anonymous page; throws when it has none.</summary>
    async Task<string> AudioPlaylist(string albumId)
    {
        var page = await music.Collection(albumId);
        return page.AudioPlaylistId ?? throw new UpstreamException("this album has no playlist YouTube Music could save");
    }

    public async Task<bool> IsSaved(string albumId)
    {
        var playlist = await AudioPlaylist(albumId);
        var (_, ids) = await Current();
        return ids.Contains(playlist);
    }

    /// <summary>Saves the album to the library (like/like) or removes it (like/removelike).</summary>
    public async Task Save(string albumId, bool save)
    {
        var playlist = await AudioPlaylist(albumId);
        using (await Call(save ? "like/like" : "like/removelike", $"\"target\":{{\"playlistId\":{Music.Quote(playlist)}}}")) { }
        lock (gate) edits[playlist] = (save, Now);
        browseIds.Set(playlist, albumId, TimeSpan.FromDays(7));
        saved.Forget(Key("saved"));
    }
}
