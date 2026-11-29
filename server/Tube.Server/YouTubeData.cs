using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tube.Server;

/// <summary>The YouTube Data API daily quota is used up: not the account's fault, so it is not marked expired.</summary>
public sealed class QuotaException() : Exception("YouTube API quota exceeded for today; try again tomorrow");

/// <summary>
/// The signed-in account through the official YouTube Data API v3 (Bearer token from <see cref="GoogleAuth"/>):
/// library, liked music, private playlists, ratings, adding to and creating playlists. Everything is
/// mapped to the same neutral models the Innertube parsers produce. Lists are cached briefly and
/// forgotten on any write.
/// </summary>
public sealed partial class YouTubeData(HttpClient http, GoogleAuth auth, TimeProvider? clock = null)
{
    const string Base = "https://www.googleapis.com/youtube/v3/";
    const int MaxLibraryItems = 500;
    const int MaxPlaylistItems = 1000;
    const int ContainsCheckLimit = 25;
    internal const int HomeLiked = 30;
    internal const string MusicCategory = "10";

    static readonly TimeSpan ListTtl = TimeSpan.FromSeconds(60);

    readonly TtlCache<Card[]> playlists = new(4, clock);
    readonly TtlCache<Track[]> liked = new(4, clock);
    readonly TtlCache<Card[]> subscriptions = new(4, clock);
    readonly TtlCache<Collection> collections = new(50, clock);
    readonly TtlCache<string> ratings = new(500, clock);

    public GoogleAuth Auth => auth;

    string Key(string k) => auth.Generation + "|" + k;

    // ---- HTTP ----------------------------------------------------------------------------------------

    /// <summary>
    /// One Data API call. A 401 forces one token refresh and a retry; a second 401 marks the account
    /// expired (<see cref="AccountException"/>). quotaExceeded is a <see cref="QuotaException"/>.
    /// </summary>
    async Task<JsonDocument> Send(HttpMethod method, string pathAndQuery, string? json, CancellationToken ct = default)
    {
        var token = await auth.AccessToken(null, ct);
        for (var attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(method, Base + pathAndQuery);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json is not null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            else if (method != HttpMethod.Get) req.Content = new ByteArrayContent([]);
            using var res = await http.SendAsync(req, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (res.StatusCode == HttpStatusCode.Unauthorized)
            {
                if (attempt == 0) { token = await auth.AccessToken(token, ct); continue; }
                auth.MarkExpired();
                throw new AccountException("expired");
            }
            JsonDocument doc;
            try { doc = JsonDocument.Parse(body.Length == 0 ? "{}" : body); }
            catch (JsonException) { throw new UpstreamException($"YouTube API answered {(int)res.StatusCode} with unreadable JSON"); }
            if (res.IsSuccessStatusCode) return doc;
            using (doc)
            {
                var reason = doc.RootElement.At("error", "errors", 0, "reason").Str();
                if (reason is "quotaExceeded" or "dailyLimitExceeded" or "rateLimitExceeded") throw new QuotaException();
                if (res.StatusCode == HttpStatusCode.NotFound) throw new UpstreamException("not found");
                throw new UpstreamException($"YouTube API answered {(int)res.StatusCode}" + (reason.Length > 0 ? $" ({reason})" : ""));
            }
        }
    }

    Task<JsonDocument> Get(string pathAndQuery, CancellationToken ct = default) => Send(HttpMethod.Get, pathAndQuery, null, ct);

    /// <summary>Every page of a list call (pageToken), up to <paramref name="max"/> items.</summary>
    async Task<List<T>> Pages<T>(string pathAndQuery, int max, Func<JsonElement, T?> map) where T : class
    {
        var list = new List<T>();
        string? page = null;
        var calls = 0;
        do
        {
            calls++;
            using var doc = await Get(pathAndQuery + (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page)));
            foreach (var item in doc.RootElement.At("items").Items())
                if (map(item) is { } v) list.Add(v);
            page = doc.RootElement.At("nextPageToken").Str() is { Length: > 0 } next ? next : null;
            // Filtered lists (liked music) stop after twice the pages the cap needs.
        } while (page is not null && list.Count < max && calls < max / 50 * 2 + 1);
        return list.Count > max ? list.GetRange(0, max) : list;
    }

    // ---- mapping -------------------------------------------------------------------------------------

    /// <summary>A good-sized thumbnail URL from a Data API thumbnails object (high, then smaller, then larger).</summary>
    internal static string Thumb(JsonElement thumbnails)
    {
        foreach (var size in new[] { "high", "medium", "standard", "maxres", "default" })
        {
            var url = thumbnails.At(size, "url").Str();
            if (url.Length > 0) return Parse.SizeThumb(url, 544);
        }
        return "";
    }

    /// <summary>
    /// The artist name of a channel: "Daft Punk - Topic" (auto-generated artist channels) is "Daft Punk",
    /// and "GustavoCeratiVEVO" is "Gustavo Cerati" (VEVO dropped, the joined words split).
    /// </summary>
    internal static string Artist(string channelTitle)
    {
        if (channelTitle.EndsWith(" - Topic", StringComparison.Ordinal)) return channelTitle[..^" - Topic".Length];
        if (channelTitle.Length > 4 && channelTitle.EndsWith("VEVO", StringComparison.Ordinal))
        {
            var bare = channelTitle[..^4].TrimEnd();
            if (bare.Contains(' ')) return bare;
            var sb = new StringBuilder();
            for (var i = 0; i < bare.Length; i++)
            {
                if (i > 0 && char.IsUpper(bare[i]) && char.IsLower(bare[i - 1])) sb.Append(' ');
                sb.Append(bare[i]);
            }
            return sb.ToString();
        }
        return channelTitle;
    }

    [GeneratedRegex(@"^P(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$")]
    private static partial Regex IsoDuration();

    /// <summary>ISO 8601 durations ("PT4M36S", "PT1H2M3S", "P1DT2H") to seconds; 0 when unreadable.</summary>
    internal static int Seconds(string iso)
    {
        var m = IsoDuration().Match(iso);
        if (!m.Success || iso is "P" or "PT") return 0;
        long N(int g) => m.Groups[g].Success ? long.Parse(m.Groups[g].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
        var total = N(1) * 86400 + N(2) * 3600 + N(3) * 60 + N(4);
        return total > int.MaxValue ? 0 : (int)total;
    }

    static Track MakeTrack(string id, string title, string channelId, string channelTitle, int duration, string thumb)
    {
        var name = Artist(channelTitle);
        Ref[] artists = name.Length > 0 ? [new Ref(channelId.StartsWith("UC", StringComparison.Ordinal) ? channelId : "", name)] : [];
        return new Track(id, title, artists, null, duration, thumb);
    }

    /// <summary>A track from a videos.list item (snippet + contentDetails).</summary>
    internal static Track? VideoTrack(JsonElement v)
    {
        var id = v.At("id").Str();
        var s = v.At("snippet");
        if (!Ids.Video(id)) return null;
        return MakeTrack(id, s.At("title").Str(), s.At("channelId").Str(), s.At("channelTitle").Str(),
            Seconds(v.At("contentDetails", "duration").Str()), Thumb(s.At("thumbnails")));
    }

    /// <summary>
    /// A track from a playlistItems.list item (duration 0, filled in later). Deleted and private videos
    /// (no owner channel) are skipped.
    /// </summary>
    internal static Track? PlaylistItemTrack(JsonElement it)
    {
        var s = it.At("snippet");
        var id = s.At("resourceId", "videoId").Str();
        if (id.Length == 0) id = it.At("contentDetails", "videoId").Str();
        var owner = s.At("videoOwnerChannelTitle").Str();
        if (!Ids.Video(id) || owner.Length == 0) return null;
        return MakeTrack(id, s.At("title").Str(), s.At("videoOwnerChannelId").Str(), owner, 0, Thumb(s.At("thumbnails")));
    }

    /// <summary>A playlist card from a playlists.list item. Opens through /api/playlist/{id}.</summary>
    internal static Card? PlaylistCard(JsonElement p)
    {
        var id = p.At("id").Str();
        if (!Ids.Browse(id)) return null;
        var s = p.At("snippet");
        var count = p.At("contentDetails", "itemCount");
        var subtitle = count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var n) ? (n == 1 ? "1 song" : $"{n} songs") : "";
        return new Card("playlist", id, s.At("title").Str(), subtitle, Thumb(s.At("thumbnails")), null);
    }

    /// <summary>An artist card (the channel's page) from a subscriptions.list item.</summary>
    internal static Card? SubscriptionCard(JsonElement sub)
    {
        var s = sub.At("snippet");
        var id = s.At("resourceId", "channelId").Str();
        if (!id.StartsWith("UC", StringComparison.Ordinal) || !Ids.Browse(id)) return null;
        return new Card("artist", id, Artist(s.At("title").Str()), "", ChannelThumb(Thumb(s.At("thumbnails"))), null);
    }

    [GeneratedRegex(@"=s\d+(-[^/=]*)?$")]
    private static partial Regex ChannelSize();

    /// <summary>Channel avatars (yt3.ggpht.com/...=s88-c-k-...) asked for at tile size.</summary>
    internal static string ChannelThumb(string url) => ChannelSize().Replace(url, "=s544-c-k-c0x00ffffff-no-rj");

    static Card SongCard(Track t) =>
        new("song", t.Id, t.Title, string.Join(", ", t.Artists.Select(a => a.Name)), t.Thumb, t);

    // ---- library -------------------------------------------------------------------------------------

    /// <summary>The account's own playlists (playlists.list mine=true), newest first as Google returns them.</summary>
    public Task<Card[]> Playlists() => playlists.Get(Key("playlists"), async () =>
        (await Pages("playlists?part=snippet,contentDetails&mine=true&maxResults=50", MaxLibraryItems, PlaylistCard)).ToArray(), _ => ListTtl);

    /// <summary>Liked videos that are music (category 10), from videos.list myRating=like.</summary>
    public Task<Track[]> Liked() => liked.Get(Key("liked"), async () =>
        (await Pages("videos?part=snippet,contentDetails&myRating=like&maxResults=50", MaxLibraryItems,
            v => v.At("snippet", "categoryId").Str() == MusicCategory ? VideoTrack(v) : null)).ToArray(), _ => ListTtl);

    /// <summary>
    /// Artists = the artists of the liked songs, most liked first (thumbnails from channels.list).
    /// Not subscriptions: those also hold tech, gaming and gear channels, and YouTube's topic tags
    /// cannot tell a guitar-pedal channel from a band.
    /// </summary>
    public Task<Card[]> Subscriptions() => subscriptions.Get(Key("subscriptions"), async () =>
    {
        // The artists behind the liked songs, most liked first. One entry per artist: "Soda Stereo",
        // "Soda Stereo - Topic" and "SodaStereoVEVO" are the same person (NormName), shown with the
        // cleanest name and opened through the channel with the most likes.
        var likedTracks = await Liked();
        var groups = likedTracks.SelectMany(t => t.Artists).Where(a => a.Id.StartsWith("UC", StringComparison.Ordinal))
            .GroupBy(a => NormName(a.Name)).Where(g => g.Key.Length > 0)
            .Select(g => (Ids: g.GroupBy(a => a.Id).OrderByDescending(x => x.Count()).Select(x => x.Key).ToList(),
                          Name: g.Select(a => a.Name).OrderByDescending(n => n.Contains(' ')).First(), Count: g.Count()))
            .OrderByDescending(g => g.Count).ToList();

        var ids = groups.Select(g => g.Ids[0]).Distinct().ToList();
        var thumbs = new Dictionary<string, string>();
        for (var i = 0; i < ids.Count; i += 50)
        {
            var batch = string.Join(",", ids.Skip(i).Take(50));
            using var doc = await Get("channels?part=snippet&maxResults=50&id=" + Uri.EscapeDataString(batch));
            foreach (var c in doc.RootElement.At("items").Items())
                if (ChannelCard(c) is { } card) thumbs[card.Id] = card.Thumb;
        }
        return groups.Where(g => thumbs.ContainsKey(g.Ids[0]))
            .Select(g => new Card("artist", g.Ids[0], g.Name, g.Count == 1 ? "1 liked song" : $"{g.Count} liked songs", thumbs[g.Ids[0]], null))
            .ToArray();
    }, _ => ArtistsTtl);

    /// <summary>An artist name for matching: letters and digits only, lower case ("SodaStereoVEVO" = "Soda Stereo").</summary>
    internal static string NormName(string name) =>
        new string(Artist(name).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    static readonly TimeSpan ArtistsTtl = TimeSpan.FromMinutes(10);

    /// <summary>An artist card from a channels.list item (snippet).</summary>
    internal static Card? ChannelCard(JsonElement c)
    {
        var id = c.At("id").Str();
        if (!id.StartsWith("UC", StringComparison.Ordinal) || !Ids.Browse(id)) return null;
        var s = c.At("snippet");
        return new Card("artist", id, Artist(s.At("title").Str()), "", ChannelThumb(Thumb(s.At("thumbnails"))), null);
    }


    /// <summary>A section that failed upstream is empty; account and quota errors are not swallowed.</summary>
    static async Task<T[]> Section<T>(Task<T[]> t)
    {
        try { return await t; }
        catch (Exception e) when (e is UpstreamException or GoogleException or HttpRequestException || e is TaskCanceledException) { return []; }
    }

    internal const string LikedTitle = "Liked music";

    /// <summary>The "Liked music" tile that opens playlist LM (liked songs), first in the playlists.</summary>
    static Card LikedCard(Track[] tracks) =>
        new("playlist", "LM", LikedTitle, tracks.Length == 1 ? "1 song" : $"{tracks.Length} songs", tracks.FirstOrDefault()?.Thumb ?? "", null);

    /// <summary>The library. Albums and history are not in the Data API, so they are always empty.</summary>
    public async Task<LibraryResult> Library()
    {
        var p = Section(Playlists());
        var l = Section(Liked());
        var a = Section(Subscriptions());
        await Task.WhenAll(p, l, a);
        return new LibraryResult([LikedCard(l.Result), .. p.Result], l.Result, [], a.Result, []);
    }

    /// <summary>The signed-in home: liked songs (first 30, "Open" LM for all), the account's playlists, subscribed artists.</summary>
    public async Task<HomeResult> Home()
    {
        var p = Section(Playlists());
        var l = Section(Liked());
        var a = Section(Subscriptions());
        await Task.WhenAll(p, l, a);
        var shelves = new List<Shelf>();
        if (l.Result.Length > 0) shelves.Add(new Shelf("Liked songs", l.Result.Take(HomeLiked).Select(SongCard).ToArray(), "liked", "LM"));
        if (p.Result.Length > 0) shelves.Add(new Shelf("Your playlists", p.Result, "playlists"));
        if (a.Result.Length > 0) shelves.Add(new Shelf("Artists", a.Result, "artists"));
        return new HomeResult(shelves.ToArray());
    }

    /// <summary>Liked music as a playlist page (ids LM / LL).</summary>
    public async Task<Collection> LikedCollection(string browseId)
    {
        var tracks = await Liked();
        return new Collection("playlist", browseId, LikedTitle, tracks.Length == 1 ? "1 song" : $"{tracks.Length} songs",
            tracks.FirstOrDefault()?.Thumb ?? "", [], tracks);
    }

    /// <summary>
    /// A playlist through the Data API (how private playlists open): title and art from playlists.list,
    /// tracks from playlistItems.list (up to 1000), durations from videos.list in batches of 50.
    /// </summary>
    public Task<Collection> Playlist(string playlistId) => collections.Get(Key("pl|" + playlistId), async () =>
    {
        var id = Uri.EscapeDataString(playlistId);
        string title, channel, thumb;
        using (var doc = await Get($"playlists?part=snippet&id={id}&maxResults=1"))
        {
            var s = doc.RootElement.At("items", 0, "snippet");
            if (s.ValueKind != JsonValueKind.Object) throw new UpstreamException("not found");
            title = s.At("title").Str();
            channel = s.At("channelTitle").Str();
            thumb = Thumb(s.At("thumbnails"));
        }
        var tracks = await Pages($"playlistItems?part=snippet,contentDetails&playlistId={id}&maxResults=50", MaxPlaylistItems, PlaylistItemTrack);
        var durations = await Durations(tracks.Select(t => t.Id).Distinct().ToList());
        var filled = tracks.Select(t => durations.TryGetValue(t.Id, out var d) ? t with { Duration = d } : t).ToArray();
        return new Collection("playlist", "VL" + playlistId, title, channel, thumb, [], filled);
    }, _ => ListTtl);

    /// <summary>Durations for video ids (videos.list part=contentDetails, 50 ids per call, 1 unit each).</summary>
    async Task<Dictionary<string, int>> Durations(List<string> ids)
    {
        var map = new Dictionary<string, int>();
        for (var i = 0; i < ids.Count; i += 50)
        {
            var batch = string.Join(",", ids.Skip(i).Take(50));
            using var doc = await Get($"videos?part=contentDetails&id={batch}&maxResults=50");
            foreach (var v in doc.RootElement.At("items").Items())
                map[v.At("id").Str()] = Seconds(v.At("contentDetails", "duration").Str());
        }
        return map;
    }

    // ---- ratings -------------------------------------------------------------------------------------

    /// <summary>"like", "dislike" or "none" (videos.getRating).</summary>
    public Task<string> Rating(string videoId) => ratings.Get(Key(videoId), async () =>
    {
        using var doc = await Get($"videos/getRating?id={videoId}");
        return doc.RootElement.At("items", 0, "rating").Str() switch { "like" => "like", "dislike" => "dislike", _ => "none" };
    }, _ => TimeSpan.FromMinutes(5));

    internal static bool ValidRating(string rating) => rating is "like" or "dislike" or "none";

    /// <summary>videos.rate: like, dislike or none (removes the rating).</summary>
    public async Task Rate(string videoId, string rating)
    {
        if (!ValidRating(rating)) throw new ArgumentException("rating must be like, dislike or none");
        using (await Send(HttpMethod.Post, $"videos/rate?id={videoId}&rating={rating}", null)) { }
        ratings.Forget(Key(videoId));
        Changed();
    }

    // ---- playlists -----------------------------------------------------------------------------------

    /// <summary>
    /// The account's playlists to add a video to. Contains is checked (one playlistItems.list per
    /// playlist) only when there are at most 25 playlists; otherwise it is false.
    /// </summary>
    public async Task<PlaylistOptions> AddablePlaylists(string videoId)
    {
        var mine = await Playlists();
        var check = mine.Length <= ContainsCheckLimit;
        var options = await Task.WhenAll(mine.Select(async p =>
            new PlaylistOption(p.Id, p.Title, p.Thumb, check && await Contains(p.Id, videoId))));
        return new PlaylistOptions(options);
    }

    async Task<bool> Contains(string playlistId, string videoId)
    {
        try
        {
            using var doc = await Get($"playlistItems?part=id&playlistId={Uri.EscapeDataString(playlistId)}&videoId={videoId}&maxResults=1");
            return doc.RootElement.At("items", 0).ValueKind == JsonValueKind.Object;
        }
        catch (Exception e) when (e is UpstreamException or HttpRequestException || e is TaskCanceledException) { return false; }
    }

    /// <summary>Playlist ids without the "VL" browse prefix.</summary>
    internal static string Bare(string playlistId) => playlistId.StartsWith("VL", StringComparison.Ordinal) ? playlistId[2..] : playlistId;

    internal static string InsertBody(string playlistId, string videoId) =>
        $"{{\"snippet\":{{\"playlistId\":{Music.Quote(playlistId)},\"resourceId\":{{\"kind\":\"youtube#video\",\"videoId\":{Music.Quote(videoId)}}}}}}}";

    internal static string CreateBody(string title) =>
        $"{{\"snippet\":{{\"title\":{Music.Quote(title)}}},\"status\":{{\"privacyStatus\":\"private\"}}}}";

    /// <summary>playlistItems.insert.</summary>
    public async Task AddToPlaylist(string playlistId, string videoId)
    {
        var bare = Bare(playlistId);
        using (await Send(HttpMethod.Post, "playlistItems?part=snippet", InsertBody(bare, videoId))) { }
        collections.Forget(Key("pl|" + bare));
        Changed();
    }

    /// <summary>Creates a private playlist (playlists.insert), optionally with a first song; returns its id.</summary>
    public async Task<string> CreatePlaylist(string title, string? videoId)
    {
        string id;
        using (var doc = await Send(HttpMethod.Post, "playlists?part=snippet,status", CreateBody(title)))
            id = doc.RootElement.At("id").Str();
        if (id.Length == 0) throw new UpstreamException("YouTube did not create the playlist");
        Changed();
        if (videoId is not null) await AddToPlaylist(id, videoId);
        return id;
    }

    /// <summary>Any write: the cached lists may be stale.</summary>
    void Changed()
    {
        playlists.Forget(Key("playlists"));
        liked.Forget(Key("liked"));
        subscriptions.Forget(Key("subscriptions"));
    }
}
