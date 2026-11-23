using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Tube.Server;

/// <summary>Thrown when YouTube answers with an error or something we cannot read.</summary>
public sealed class UpstreamException(string message) : Exception(message);

/// <summary>An account-only call without a usable sign-in. State is "anonymous" or "expired".</summary>
public sealed class AccountException(string state) : Exception(state == "expired" ? "YouTube Music sign-in expired" : "not signed in")
{
    public string State { get; } = state;
}

/// <summary>
/// Metadata from YouTube Music's private API (the WEB_REMIX client the website uses), cached.
/// With an account (TUBE_COOKIES) calls are signed in; when YouTube refuses the cookies the call
/// is repeated anonymously and the account is reported expired. Audio does not come from here;
/// see <see cref="Resolver"/>.
/// </summary>
public sealed class Music(HttpClient http, Options opts, Account? account = null)
{
    const string Base = "https://music.youtube.com/youtubei/v1/";

    // Filtered-search params, as sent by the website's filter chips.
    const string SongsFilter = "EgWKAQIIAWoKEAkQBRAKEAMQBA%3D%3D";
    const string AlbumsFilter = "EgWKAQIYAWoKEAkQAxAEEAkQBQ%3D%3D";
    const string ArtistsFilter = "EgWKAQIgAWoKEAkQAxAEEAkQBQ%3D%3D";
    const string PlaylistsFilter = "EgeKAQQoADgBagwQDhAKEAMQBRAJEAQ%3D";

    const int MaxPlaylistTracks = 500;
    const int HomePages = 3;

    // Every cache key starts with Scope ("a|" signed in, "n|" anonymous), so the two never mix.
    readonly TtlCache<SearchResult> searches = new(200);
    readonly TtlCache<HomeResult> home = new(4);
    readonly TtlCache<Collection> collections = new(200);
    readonly TtlCache<ArtistPage> artists = new(100);
    readonly TtlCache<RadioResult> radios = new(100);
    readonly TtlCache<LibraryResult> library = new(2);
    readonly TtlCache<string> likes = new(500);
    readonly TtlCache<string> names = new(2);

    static readonly TimeSpan Short = TimeSpan.FromMinutes(30);
    static readonly TimeSpan Long = TimeSpan.FromHours(6);

    public Account Account { get; } = account ?? new Account(null);

    // Visitor ids, taken from the first response. Continuations (more home shelves) come back empty
    // without one. The account keeps its own.
    volatile string? visitor;
    volatile string? accountVisitor;

    /// <summary>"a|" when signed in, "n|" otherwise: the first part of every cache key.</summary>
    internal string Scope => Account.SignedIn ? "a|" : "n|";

    sealed class SignedOutException : Exception;

    /// <summary>
    /// One InnerTube call. Signed in when the account is usable; a refused sign-in (401/403, or a
    /// logged-out response) marks the account expired and repeats the call anonymously, unless
    /// <paramref name="accountOnly"/>, which throws <see cref="AccountException"/> instead.
    /// </summary>
    async Task<JsonDocument> Call(string endpoint, string bodyFields, string query, CancellationToken ct, bool accountOnly = false)
    {
        var s = Account.SignedIn ? Account.Session : null;
        if (s is null && accountOnly) throw new AccountException(Account.State);
        if (s is not null)
        {
            try { return await Send(endpoint, bodyFields, query, s, ct); }
            catch (SignedOutException)
            {
                Account.MarkExpired();
                if (accountOnly) throw new AccountException("expired");
            }
        }
        return await Send(endpoint, bodyFields, query, null, ct);
    }

    async Task<JsonDocument> Send(string endpoint, string bodyFields, string query, Session? s, CancellationToken ct)
    {
        var region = opts.Region.Length > 0 ? $",\"gl\":{Quote(opts.Region)}" : "";
        var v = s is null ? visitor : accountVisitor;
        var visitorField = v is not null ? $",\"visitorData\":{Quote(v)}" : "";
        var body = $"{{\"context\":{{\"client\":{{\"clientName\":\"WEB_REMIX\",\"clientVersion\":{Quote(opts.ClientVersion)},\"hl\":{Quote(opts.Lang)}{region}{visitorField}}}}}{(bodyFields.Length > 0 ? "," : "")}{bodyFields}}}";
        using var req = new HttpRequestMessage(HttpMethod.Post, Base + endpoint + "?prettyPrint=false" + query)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        req.Headers.TryAddWithoutValidation("Origin", Account.Origin);
        req.Headers.TryAddWithoutValidation("Referer", Account.Origin + "/");
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36");
        req.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
        if (v is not null) req.Headers.TryAddWithoutValidation("X-Goog-Visitor-Id", v);
        if (s is not null)
        {
            req.Headers.TryAddWithoutValidation("Cookie", s.Cookie);
            req.Headers.TryAddWithoutValidation("Authorization", Account.Authorization(s));
            req.Headers.TryAddWithoutValidation("X-Goog-AuthUser", "0");
            req.Headers.TryAddWithoutValidation("X-Origin", Account.Origin);
        }

        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (s is not null && res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw new SignedOutException();
        if (!res.IsSuccessStatusCode) throw new UpstreamException($"YouTube Music answered {(int)res.StatusCode} to {endpoint}");
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        JsonDocument doc;
        try { doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct); }
        catch (JsonException) { throw new UpstreamException($"YouTube Music sent unreadable JSON for {endpoint}"); }
        if (s is not null)
        {
            if (Parse.LoggedOut(doc.RootElement)) { doc.Dispose(); throw new SignedOutException(); }
            Account.MarkOk();
        }
        if (v is null)
        {
            var got = doc.RootElement.At("responseContext", "visitorData").Str();
            if (got.Length is > 0 and < 512)
            {
                if (s is null) visitor = got;
                else accountVisitor = got;
            }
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

    public Task<SearchResult> Search(string q) => searches.Get(Scope + q.ToLowerInvariant(), async () =>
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

    /// <summary>Home. Signed in, FEmusic_home is the account's personalized feed (cached per scope).</summary>
    public Task<HomeResult> Home() => home.Get(Scope + "home", async () =>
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

    public Task<Collection> Collection(string browseId) => collections.Get(Scope + browseId, async () =>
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

    public Task<ArtistPage> Artist(string id) => artists.Get(Scope + id, async () =>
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
        var key = $"{Scope}{videoId}|{playlistId}|{continuation}";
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

    // ---- Account (signed-in only) ----------------------------------------------------------------

    static async Task<List<Card>> Section(Task<List<Card>> t)
    {
        try { return await t; }
        catch (Exception e) when (e is UpstreamException or HttpRequestException or TaskCanceledException) { return []; }
    }

    async Task<List<Card>> LibraryPage(string browseId)
    {
        using var doc = await Call("browse", $"\"browseId\":{Quote(browseId)}", "", CancellationToken.None, accountOnly: true);
        return Parse.LibraryCards(doc.RootElement);
    }

    /// <summary>The library: playlists, liked songs, albums, artists, history. Sections that fail are empty.</summary>
    public Task<LibraryResult> Library()
    {
        if (!Account.SignedIn) return Task.FromException<LibraryResult>(new AccountException(Account.State));
        return library.Get("a|library", async () =>
        {
            var playlists = Section(LibraryPage("FEmusic_liked_playlists"));
            var liked = Section(LibraryPage("FEmusic_liked_videos"));
            var albums = Section(LibraryPage("FEmusic_liked_albums"));
            var artistList = Section(LibraryPage("FEmusic_library_corpus_track_artists"));
            var history = Section(LibraryPage("FEmusic_history"));
            await Task.WhenAll(playlists, liked, albums, artistList, history);
            return new LibraryResult(
                playlists.Result.Where(c => c.Kind == "playlist").ToArray(),
                liked.Result.Select(c => c.Track).OfType<Track>().ToArray(),
                albums.Result.Where(c => c.Kind == "album").ToArray(),
                artistList.Result.Where(c => c.Kind == "artist").ToArray(),
                history.Result.Select(c => c.Track).OfType<Track>().ToArray());
        }, _ => TimeSpan.FromMinutes(5));
    }

    /// <summary>The like/... endpoint for a rating: like, dislike, or none (remove the rating). Null for anything else.</summary>
    internal static string? RateEndpoint(string rating) => rating switch
    {
        "like" => "like/like",
        "dislike" => "like/dislike",
        "none" => "like/removelike",
        _ => null,
    };

    internal static string RateFields(string videoId) => $"\"target\":{{\"videoId\":{Quote(videoId)}}}";

    public async Task Rate(string videoId, string rating)
    {
        var endpoint = RateEndpoint(rating) ?? throw new ArgumentException("rating must be like, dislike or none");
        using (await Call(endpoint, RateFields(videoId), "", CancellationToken.None, accountOnly: true)) { }
        likes.Forget("a|" + videoId);
        library.Forget("a|library");
        collections.Forget("a|VLLM");
    }

    /// <summary>The account's rating of a video ("like", "dislike", "none"), from its `next` response.</summary>
    public Task<string> LikeStatus(string videoId)
    {
        if (!Account.SignedIn) return Task.FromException<string>(new AccountException(Account.State));
        return likes.Get("a|" + videoId, async () =>
        {
            using var doc = await Call("next", $"\"videoId\":{Quote(videoId)},\"isAudioOnly\":true", "", CancellationToken.None, accountOnly: true);
            return Parse.LikeStatus(doc.RootElement);
        }, _ => TimeSpan.FromMinutes(5));
    }

    /// <summary>The playlists the account can add a video to.</summary>
    public async Task<PlaylistOptions> AddablePlaylists(string videoId)
    {
        using var doc = await Call("playlist/get_add_to_playlist", $"\"videoIds\":[{Quote(videoId)}]", "", CancellationToken.None, accountOnly: true);
        return new PlaylistOptions(Parse.AddToPlaylist(doc.RootElement));
    }

    /// <summary>Playlist ids without the "VL" browse prefix, as the edit endpoints want them.</summary>
    internal static string Bare(string playlistId) => playlistId.StartsWith("VL", StringComparison.Ordinal) ? playlistId[2..] : playlistId;

    internal static string AddFields(string playlistId, string videoId) =>
        $"\"playlistId\":{Quote(Bare(playlistId))},\"actions\":[{{\"action\":\"ACTION_ADD_VIDEO\",\"addedVideoId\":{Quote(videoId)},\"dedupeOption\":\"DEDUPE_OPTION_SKIP\"}}]";

    public async Task AddToPlaylist(string playlistId, string videoId)
    {
        using var doc = await Call("browse/edit_playlist", AddFields(playlistId, videoId), "", CancellationToken.None, accountOnly: true);
        var status = doc.RootElement.At("status").Str();
        if (status.Length > 0 && status != "STATUS_SUCCEEDED") throw new UpstreamException("YouTube Music did not add the song (" + status + ")");
        collections.Forget("a|VL" + Bare(playlistId));
        library.Forget("a|library");
    }

    internal static string CreateFields(string title, string? videoId) =>
        $"\"title\":{Quote(title)},\"description\":\"\",\"privacyStatus\":\"PRIVATE\"" + (videoId is null ? "" : $",\"videoIds\":[{Quote(videoId)}]");

    /// <summary>Creates a private playlist (optionally with a first song); returns its id.</summary>
    public async Task<string> CreatePlaylist(string title, string? videoId)
    {
        using var doc = await Call("playlist/create", CreateFields(title, videoId), "", CancellationToken.None, accountOnly: true);
        var id = doc.RootElement.At("playlistId").Str();
        if (id.Length == 0) throw new UpstreamException("YouTube Music did not create the playlist");
        library.Forget("a|library");
        return id;
    }

    /// <summary>The account's display name, or null (not signed in, or not found). Cached for an hour.</summary>
    public async Task<string?> AccountName()
    {
        if (!Account.SignedIn) return null;
        try
        {
            var name = await names.Get("a|name", async () =>
            {
                using var doc = await Call("account/account_menu", "", "", CancellationToken.None, accountOnly: true);
                return Parse.AccountName(doc.RootElement);
            }, n => n.Length > 0 ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(5));
            return name.Length > 0 ? name : null;
        }
        catch (Exception e) when (e is UpstreamException or AccountException or HttpRequestException or TaskCanceledException) { return null; }
    }
}
