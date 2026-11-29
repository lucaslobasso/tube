using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Tube.Server;

/// <summary>Thrown when YouTube answers with an error or something we cannot read.</summary>
public sealed class UpstreamException(string message) : Exception(message);

/// <summary>An account-only call without a usable sign-in. State is "anonymous" or "expired".</summary>
public sealed class AccountException(string state) : Exception(state == "expired" ? "Google sign-in expired; sign in again" : "not signed in")
{
    public string State { get; } = state;
}

/// <summary>
/// Metadata from YouTube Music's private API (the WEB_REMIX client the website uses), always
/// anonymous, cached. The signed-in account goes through the official Data API instead
/// (<see cref="YouTubeData"/>). Audio does not come from here; see <see cref="Resolver"/>.
/// </summary>
public sealed class Music(HttpClient http, Options opts)
{
    const string Base = "https://music.youtube.com/youtubei/v1/";
    const string Origin = "https://music.youtube.com";

    // Filtered-search params, as sent by the website's filter chips.
    const string SongsFilter = "EgWKAQIIAWoKEAkQBRAKEAMQBA%3D%3D";
    const string AlbumsFilter = "EgWKAQIYAWoKEAkQAxAEEAkQBQ%3D%3D";
    const string ArtistsFilter = "EgWKAQIgAWoKEAkQAxAEEAkQBQ%3D%3D";
    const string PlaylistsFilter = "EgeKAQQoADgBagwQDhAKEAMQBRAJEAQ%3D";

    const int MaxPlaylistTracks = 500;
    const int HomePages = 3;
    const int MaxArtistAlbums = 200;

    readonly TtlCache<SearchResult> searches = new(200);
    readonly TtlCache<HomeResult> home = new(4);
    readonly TtlCache<Collection> collections = new(200);
    readonly TtlCache<ArtistPage> artists = new(100);
    readonly TtlCache<RadioResult> radios = new(100);
    readonly TtlCache<Meta> metas = new(500);
    readonly TtlCache<Lyrics> lyrics = new(200);

    static readonly TimeSpan Short = TimeSpan.FromMinutes(30);
    static readonly TimeSpan Long = TimeSpan.FromHours(6);

    // The visitor id, taken from the first response. Continuations (more home shelves) come back
    // empty without one.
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
        req.Headers.TryAddWithoutValidation("Origin", Origin);
        req.Headers.TryAddWithoutValidation("Referer", Origin + "/");
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36");
        req.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
        if (v is not null) req.Headers.TryAddWithoutValidation("X-Goog-Visitor-Id", v);

        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode) throw new UpstreamException($"YouTube Music answered {(int)res.StatusCode} to {endpoint}");
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        JsonDocument doc;
        try { doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct); }
        catch (JsonException) { throw new UpstreamException($"YouTube Music sent unreadable JSON for {endpoint}"); }
        if (v is null)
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

    /// <summary>The anonymous home feed (FEmusic_home and its continuations).</summary>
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

    /// <summary>Forgets a cached playlist page (after the account changed it).</summary>
    public void Forget(string browseId) => collections.Forget(browseId);

    /// <summary>
    /// An artist page. The Albums and Singles &amp; EPs carousels are replaced by the full lists from their
    /// discography pages (kind "albums" / "singles"); related-artist carousels get kind "similar"; the
    /// top songs become the full song playlist (up to 100). Every extra call falls back to the page's own data.
    /// </summary>
    public Task<ArtistPage> Artist(string id) => artists.Get(id, async () =>
    {
        ArtistPage page;
        List<(string Title, string BrowseId, string Params)> links;
        string songsList;
        using (var doc = await Call("browse", $"\"browseId\":{Quote(id)}", "", CancellationToken.None))
        {
            page = Parse.Artist(doc.RootElement, id);
            links = Parse.ArtistDiscographyLinks(doc.RootElement);
            songsList = Parse.ArtistSongsPlaylist(doc.RootElement);
        }
        if (page.Name.Length == 0) throw new UpstreamException("not found");

        var songsTask = TopSongs(songsList);
        var lists = links.Select(async l =>
        {
            try { return await Discography(l.BrowseId, l.Params); }
            catch (Exception e) when (e is UpstreamException or HttpRequestException or TaskCanceledException) { return new List<Card>(); }
        }).ToArray();
        await Task.WhenAll(lists.Cast<Task>().Append(songsTask));

        var shelves = page.Shelves.ToList();
        for (var i = 0; i < links.Count; i++)
        {
            var l = links[i];
            var raw = lists[i].Result;
            var singles = l.Title.Contains("single", StringComparison.OrdinalIgnoreCase) || l.Title.Contains("EP", StringComparison.Ordinal);
            var cards = (singles ? raw.Where(c => c.Kind == "album" && !Parse.IsFullAlbum(c)) : raw.Where(Parse.IsFullAlbum))
                .DistinctBy(c => c.Id).Take(MaxArtistAlbums).ToArray();
            var kind = singles ? "singles" : "albums";
            var at = shelves.FindIndex(s => s.Title == l.Title);
            if (cards.Length == 0)
            {
                // Keep the carousel, tagged, when the discography call failed or was empty.
                if (at >= 0) shelves[at] = shelves[at] with { Kind = kind };
                continue;
            }
            var shelf = new Shelf(l.Title, cards, kind);
            if (at >= 0) shelves[at] = shelf;
            else shelves.Insert(singles ? shelves.Count : 0, shelf);
        }
        var songs = songsTask.Result;
        return page with { Shelves = shelves.ToArray(), Songs = songs.Length > page.Songs.Length ? songs : page.Songs };
    }, _ => Long);

    /// <summary>Up to 100 tracks of the artist's top-songs playlist; empty on any failure.</summary>
    async Task<Track[]> TopSongs(string browseId)
    {
        if (browseId.Length == 0) return [];
        try { return (await Collection(browseId)).Tracks.Take(100).ToArray(); }
        catch (Exception e) when (e is UpstreamException or HttpRequestException or TaskCanceledException) { return []; }
    }

    /// <summary>Every tile of a discography page (browseId MPAD... + params), following continuations, up to 200.</summary>
    async Task<List<Card>> Discography(string browseId, string browseParams)
    {
        var fields = $"\"browseId\":{Quote(browseId)}" + (browseParams.Length > 0 ? $",\"params\":{Quote(Uri.UnescapeDataString(browseParams))}" : "");
        List<Card> cards;
        string? cont;
        using (var doc = await Call("browse", fields, "", CancellationToken.None))
            (cards, cont) = Parse.Grid(doc.RootElement);
        var pages = 1;
        while (cont is not null && cards.Count < MaxArtistAlbums && pages++ < 10)
        {
            using var doc = await Call("browse", $"\"continuation\":{Quote(cont)}", "", CancellationToken.None);
            var (more, next) = Parse.Grid(doc.RootElement);
            if (more.Count == 0) break;
            cards.AddRange(more);
            cont = next;
        }
        return cards;
    }

    /// <summary>Album, artist and lyrics availability of a track (one `next` call, cached 6 h).</summary>
    public async Task<TrackInfo> TrackInfo(string videoId) => (await TrackMeta(videoId)).Info;

    sealed record Meta(TrackInfo Info, string? LyricsId);

    Task<Meta> TrackMeta(string videoId) => metas.Get(videoId, async () =>
    {
        using var doc = await Call("next", $"\"videoId\":{Quote(videoId)},\"isAudioOnly\":true", "", CancellationToken.None);
        var (info, lyricsId) = Parse.TrackInfoOf(doc.RootElement, videoId);
        return new Meta(info, lyricsId);
    }, _ => Long);

    /// <summary>The lyrics of a track, or null when it has none.</summary>
    public async Task<Lyrics?> Lyrics(string videoId)
    {
        var meta = await TrackMeta(videoId);
        if (meta.LyricsId is null) return null;
        var found = await lyrics.Get(meta.LyricsId, async () =>
        {
            using var doc = await Call("browse", $"\"browseId\":{Quote(meta.LyricsId)}", "", CancellationToken.None);
            return Parse.LyricsOf(doc.RootElement) ?? new Lyrics("", null);
        }, _ => Long);
        return found.Text.Length > 0 ? found : null;
    }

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
