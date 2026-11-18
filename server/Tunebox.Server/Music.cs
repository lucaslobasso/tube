using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Tunebox.Server;

/// <summary>Thrown when YouTube answers with an error or something we cannot read.</summary>
public sealed class UpstreamException(string message) : Exception(message);

/// <summary>
/// Metadata from YouTube Music's private API (the WEB_REMIX client the website uses), cached.
/// Audio does not come from here; see <see cref="Resolver"/>.
/// </summary>
public sealed class Music(HttpClient http, Options opts)
{
    const string Base = "https://music.youtube.com/youtubei/v1/";

    // Filtered-search params, as sent by the website's filter chips.
    const string SongsFilter = "EgWKAQIIAWoKEAkQBRAKEAMQBA%3D%3D";
    const string AlbumsFilter = "EgWKAQIYAWoKEAkQAxAEEAkQBQ%3D%3D";
    const string ArtistsFilter = "EgWKAQIgAWoKEAkQAxAEEAkQBQ%3D%3D";
    const string PlaylistsFilter = "EgeKAQQoADgBagwQDhAKEAMQBRAJEAQ%3D";

    const int MaxPlaylistTracks = 500;
    const int HomePages = 3;

    readonly TtlCache<SearchResult> searches = new(200);
    readonly TtlCache<HomeResult> home = new(2);
    readonly TtlCache<Collection> collections = new(200);
    readonly TtlCache<ArtistPage> artists = new(100);
    readonly TtlCache<RadioResult> radios = new(100);

    static readonly TimeSpan Short = TimeSpan.FromMinutes(30);
    static readonly TimeSpan Long = TimeSpan.FromHours(6);

    // A logged-out visitor id, taken from the first response. Continuations (more home shelves)
    // come back empty without it.
    volatile string? visitor;

    async Task<JsonDocument> Call(string endpoint, string bodyFields, string query, CancellationToken ct)
    {
        var region = opts.Region.Length > 0 ? $",\"gl\":{Quote(opts.Region)}" : "";
        var v = visitor;
        var visitorField = v is not null ? $",\"visitorData\":{Quote(v)}" : "";
        var body = $"{{\"context\":{{\"client\":{{\"clientName\":\"WEB_REMIX\",\"clientVersion\":{Quote(opts.ClientVersion)},\"hl\":{Quote(opts.Lang)}{region}{visitorField}}}}}{(bodyFields.Length > 0 ? "," : "")}{bodyFields}}}";
        using var req = new HttpRequestMessage(HttpMethod.Post, Base + endpoint + "?prettyPrint=false" + query)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("Origin", "https://music.youtube.com");
        req.Headers.TryAddWithoutValidation("Referer", "https://music.youtube.com/");
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36");
        req.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
        if (v is not null) req.Headers.TryAddWithoutValidation("X-Goog-Visitor-Id", v);

        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode) throw new UpstreamException($"YouTube Music answered {(int)res.StatusCode} to {endpoint}");
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        JsonDocument doc;
        try { doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct); }
        catch (JsonException) { throw new UpstreamException($"YouTube Music sent unreadable JSON for {endpoint}"); }
        if (visitor is null)
        {
            var got = doc.RootElement.At("responseContext", "visitorData").Str();
            if (got.Length is > 0 and < 512) visitor = got;
        }
        return doc;
    }

    /// <summary>A JSON string literal. Built by hand because the body is tiny and AOT-friendly this way.</summary>
    internal static string Quote(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (var ch in s)
        {
            if (ch is '"' or '\\') sb.Append('\\').Append(ch);
            else if (ch < 0x20) sb.Append($"\\u{(int)ch:x4}");
            else sb.Append(ch);
        }
        return sb.Append('"').ToString();
    }

    async Task<Card[]> SearchOne(string q, string filter, CancellationToken ct)
    {
        using var doc = await Call("search", $"\"query\":{Quote(q)},\"params\":{Quote(Uri.UnescapeDataString(filter))}", "", ct);
        return Parse.SearchItems(doc.RootElement);
    }

    public Task<SearchResult> Search(string q) => searches.Get(q.ToLowerInvariant(), async () =>
    {
        // Four small filtered searches in parallel: each comes back in the classic, stable list shape.
        var ct = CancellationToken.None;
        var songs = SearchOne(q, SongsFilter, ct);
        var albums = SearchOne(q, AlbumsFilter, ct);
        var artistsTask = SearchOne(q, ArtistsFilter, ct);
        var playlists = SearchOne(q, PlaylistsFilter, ct);
        await Task.WhenAll(songs, albums, artistsTask, playlists);
        return new SearchResult(
            songs.Result.Select(c => c.Track).OfType<Track>().ToArray(),
            albums.Result.Where(c => c.Kind == "album").ToArray(),
            artistsTask.Result.Where(c => c.Kind == "artist").ToArray(),
            playlists.Result.Where(c => c.Kind == "playlist").ToArray());
    }, _ => Short);

    public Task<HomeResult> Home() => home.Get("home", async () =>
    {
        var shelves = new List<Shelf>();
        string? cont = null;
        for (var page = 0; page < HomePages; page++)
        {
            using var doc = page == 0
                ? await Call("browse", "\"browseId\":\"FEmusic_home\"", "", CancellationToken.None)
                : await Call("browse", "", $"&ctoken={Uri.EscapeDataString(cont!)}&continuation={Uri.EscapeDataString(cont!)}&type=next", CancellationToken.None);
            var (more, next) = Parse.Home(doc.RootElement);
            shelves.AddRange(more);
            cont = next;
            if (cont is null) break;
        }
        return new HomeResult(shelves.ToArray());
    }, _ => Short);

    public Task<Collection> Collection(string browseId) => collections.Get(browseId, async () =>
    {
        Collection page;
        string? cont;
        using (var doc = await Call("browse", $"\"browseId\":{Quote(browseId)}", "", CancellationToken.None))
            (page, cont) = Parse.Collection(doc.RootElement, browseId);
        if (page.Title.Length == 0 && page.Tracks.Length == 0) throw new UpstreamException("not found");

        var tracks = page.Tracks.ToList();
        while (cont is not null && tracks.Count < MaxPlaylistTracks)
        {
            using var doc = await Call("browse", $"\"continuation\":{Quote(cont)}", "", CancellationToken.None);
            var (more, next) = Parse.MoreTracks(doc.RootElement);
            if (more.Count == 0) break;
            tracks.AddRange(more);
            cont = next;
        }
        return page with { Tracks = tracks.ToArray() };
    }, c => c.Kind == "album" ? Long : Short);

    public Task<ArtistPage> Artist(string id) => artists.Get(id, async () =>
    {
        using var doc = await Call("browse", $"\"browseId\":{Quote(id)}", "", CancellationToken.None);
        var page = Parse.Artist(doc.RootElement, id);
        if (page.Name.Length == 0) throw new UpstreamException("not found");
        return page;
    }, _ => Long);

    /// <summary>
    /// The radio (endless up-next) for a track, or for a playlist id such as an artist mix.
    /// With a continuation, the next page of the same radio.
    /// </summary>
    public Task<RadioResult> Radio(string? videoId, string? playlistId, string? continuation)
    {
        var key = $"{videoId}|{playlistId}|{continuation}";
        return radios.Get(key, async () =>
        {
            var fields = new List<string>();
            if (videoId is not null) fields.Add($"\"videoId\":{Quote(videoId)}");
            fields.Add($"\"playlistId\":{Quote(playlistId ?? "RDAMVM" + videoId)}");
            fields.Add("\"isAudioOnly\":true");
            if (continuation is not null) fields.Add($"\"continuation\":{Quote(continuation)}");
            using var doc = await Call("next", string.Join(",", fields), "", CancellationToken.None);
            return Parse.Radio(doc.RootElement);
        }, _ => Short);
    }
}
