using System.Net;
using System.Text.Json;

namespace Tube.Server.Tests;

// Fixtures are small hand-written replies shaped like the YouTube Data API v3 documentation
// (playlists.list, videos.list, subscriptions.list, playlistItems.list). Not captured from a live account.
public class YouTubeDataTests : IDisposable
{
    readonly TempDir dir = new();
    readonly ManualClock clock = new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));

    public void Dispose() => dir.Dispose();

    static string Thumbs(string id) =>
        "{\"default\":{\"url\":\"https://i.ytimg.com/vi/" + id + "/default.jpg\",\"width\":120,\"height\":90}," +
        "\"medium\":{\"url\":\"https://i.ytimg.com/vi/" + id + "/mqdefault.jpg\",\"width\":320,\"height\":180}," +
        "\"high\":{\"url\":\"https://i.ytimg.com/vi/" + id + "/hqdefault.jpg\",\"width\":480,\"height\":360}}";

    static string PlaylistItem(string id, string title, int count) =>
        "{\"kind\":\"youtube#playlist\",\"etag\":\"e\",\"id\":\"" + id + "\",\"snippet\":{\"publishedAt\":\"2024-01-01T00:00:00Z\",\"channelId\":\"UCme\"," +
        "\"title\":\"" + title + "\",\"description\":\"\",\"thumbnails\":" + Thumbs("abc") + ",\"channelTitle\":\"Lucas Music\",\"localized\":{\"title\":\"" + title + "\"}}," +
        "\"contentDetails\":{\"itemCount\":" + count + "}}";

    static string Video(string id, string title, string channel, string duration, string category = "10", string channelId = "UCtopic000000000000000") =>
        "{\"kind\":\"youtube#video\",\"etag\":\"e\",\"id\":\"" + id + "\",\"snippet\":{\"publishedAt\":\"2013-05-17T00:00:00Z\",\"channelId\":\"" + channelId + "\"," +
        "\"title\":\"" + title + "\",\"thumbnails\":" + Thumbs(id) + ",\"channelTitle\":\"" + channel + "\",\"categoryId\":\"" + category + "\"}," +
        "\"contentDetails\":{\"duration\":\"" + duration + "\",\"dimension\":\"2d\",\"definition\":\"hd\"}}";

    static string Subscription(string channelId, string title) =>
        "{\"kind\":\"youtube#subscription\",\"id\":\"sub-" + channelId + "\",\"snippet\":{\"title\":\"" + title + "\",\"resourceId\":{\"kind\":\"youtube#channel\",\"channelId\":\"" + channelId + "\"}," +
        "\"thumbnails\":{\"default\":{\"url\":\"https://yt3.ggpht.com/abc=s88-c-k-c0xffffffff-no-rj-mo\"},\"high\":{\"url\":\"https://yt3.ggpht.com/abc=s800-c-k-c0xffffffff-no-rj-mo\"}}}}";

    /// <summary>A channels.list item; music channels carry a Wikipedia music topic.</summary>
    static string Channel(string id, string title, params string[] topics) =>
        "{\"kind\":\"youtube#channel\",\"id\":\"" + id + "\",\"snippet\":{\"title\":\"" + title + "\"," +
        "\"thumbnails\":{\"high\":{\"url\":\"https://yt3.ggpht.com/" + id + "=s800-c-k-c0x00ffffff-no-rj\"}}}," +
        "\"topicDetails\":{\"topicCategories\":[" + string.Join(",", topics.Select(t => "\"https://en.wikipedia.org/wiki/" + t + "\"")) + "]}}";

    static readonly Dictionary<string, string> Channels = new()
    {
        ["UCRr1xG_2WIDs18a6cIiCxeA"] = Channel("UCRr1xG_2WIDs18a6cIiCxeA", "Daft Punk", "Electronic_music", "Music"),
        ["UCtech0000000000000000"] = Channel("UCtech0000000000000000", "Tech Reviews", "Technology", "Lifestyle_(sociology)"),
        ["UCjazz0000000000000000"] = Channel("UCjazz0000000000000000", "Jazz Trio", "Jazz"),
        ["UCtopic000000000000000"] = Channel("UCtopic000000000000000", "Daft Punk - Topic", "Electronic_music"),
        ["UCvevo000000000000000"] = Channel("UCvevo000000000000000", "DaftPunkVEVO", "Pop_music"),
    };

    static (HttpStatusCode, string) ChannelsAnswer(FakeHttp.Req r) =>
        (HttpStatusCode.OK, List("channel", null, r.Query("id").Split(',').Where(Channels.ContainsKey).Select(id => Channels[id]).ToArray()));

    static string PlItem(string videoId, string title, string? owner) =>
        "{\"kind\":\"youtube#playlistItem\",\"id\":\"pli-" + videoId + "\",\"snippet\":{\"title\":\"" + title + "\",\"thumbnails\":" + (owner is null ? "{}" : Thumbs(videoId)) +
        (owner is null ? "" : ",\"videoOwnerChannelTitle\":\"" + owner + "\",\"videoOwnerChannelId\":\"UCowner00000000000000\"") +
        ",\"playlistId\":\"PLmine\",\"position\":0,\"resourceId\":{\"kind\":\"youtube#video\",\"videoId\":\"" + videoId + "\"}},\"contentDetails\":{\"videoId\":\"" + videoId + "\"}}";

    static string List(string kind, string? next, params string[] items) =>
        "{\"kind\":\"youtube#" + kind + "ListResponse\",\"etag\":\"e\"" + (next is null ? "" : ",\"nextPageToken\":\"" + next + "\"") +
        ",\"pageInfo\":{\"totalResults\":99,\"resultsPerPage\":50},\"items\":[" + string.Join(",", items) + "]}";

    const string TokenAnswer = "{\"access_token\":\"ya29.t\",\"expires_in\":3600,\"token_type\":\"Bearer\"}";

    /// <summary>A Data API answer for a request; token refreshes are answered here.</summary>
    static (HttpStatusCode, string) Library(FakeHttp.Req r)
    {
        var path = r.Uri.AbsolutePath;
        if (r.Uri.Host == "oauth2.googleapis.com") return (HttpStatusCode.OK, TokenAnswer);
        if (path.EndsWith("/playlists") && r.Method == "GET" && r.Query("mine") == "true")
            return r.Query("pageToken") == ""
                ? (HttpStatusCode.OK, List("playlist", "PAGE2", PlaylistItem("PLroadtrip", "Road trip", 12)))
                : (HttpStatusCode.OK, List("playlist", null, PlaylistItem("PLchill", "Chill", 1)));
        if (path.EndsWith("/videos") && r.Query("myRating") == "like")
            return (HttpStatusCode.OK, List("video", null,
                Video("IluRBvnYMoY", "Give Life Back to Music", "Daft Punk - Topic", "PT4M35S"),
                Video("cat00000001", "A cooking video", "Some Cook", "PT10M", category: "26"),
                Video("khnokW3Mw24", "Instant Crush", "DaftPunkVEVO", "PT5M38S", channelId: "UCvevo000000000000000")));
        if (path.EndsWith("/subscriptions"))
            return (HttpStatusCode.OK, List("subscription", null, Subscription("UCRr1xG_2WIDs18a6cIiCxeA", "Daft Punk"),
                Subscription("UCtech0000000000000000", "Tech Reviews"), Subscription("UCjazz0000000000000000", "Jazz Trio"), Subscription("bad", "Not a channel")));
        if (path.EndsWith("/channels")) return ChannelsAnswer(r);
        return (HttpStatusCode.NotFound, "{\"error\":{\"code\":404,\"message\":\"x\",\"errors\":[{\"reason\":\"notFound\"}]}}");
    }

    (YouTubeData yt, GoogleAuth auth) Data(FakeHttp http)
    {
        dir.SignedIn();
        var client = new HttpClient(http);
        var auth = new GoogleAuth("id", "secret", dir.Path, client, clock, new StringWriter());
        return (new YouTubeData(client, auth, clock), auth);
    }

    [Theory]
    [InlineData("Daft Punk - Topic", "Daft Punk")]
    [InlineData("GustavoCeratiVEVO", "Gustavo Cerati")]
    [InlineData("BabasonicosVEVO", "Babasonicos")]
    [InlineData("Noel Gallagher VEVO", "Noel Gallagher")]
    [InlineData("VEVO", "VEVO")]
    [InlineData("bill wurtz", "bill wurtz")]
    public void Artist_names_drop_topic_and_vevo(string channel, string name) => Assert.Equal(name, YouTubeData.Artist(channel));

    [Fact]
    public void Same_artist_matches_across_channel_names() =>
        Assert.Equal(YouTubeData.NormName("Soda Stereo - Topic"), YouTubeData.NormName("SodaStereoVEVO"));

    [Fact]
    public async Task Library_maps_playlists_liked_music_and_subscriptions()
    {
        var http = new FakeHttp(Library);
        var (yt, _) = Data(http);
        var lib = await yt.Library();

        // Liked music first (opens LM), then every page of the account's playlists.
        Assert.Equal(["LM", "PLroadtrip", "PLchill"], lib.Playlists.Select(c => c.Id));
        Assert.All(lib.Playlists, c => Assert.Equal("playlist", c.Kind));
        Assert.Equal("Road trip", lib.Playlists[1].Title);
        Assert.Equal("12 songs", lib.Playlists[1].Subtitle);
        Assert.Equal("1 song", lib.Playlists[2].Subtitle);
        Assert.Equal("https://i.ytimg.com/vi/abc/hqdefault.jpg", lib.Playlists[1].Thumb);
        Assert.Equal("2 songs", lib.Playlists[0].Subtitle);

        // Only music (category 10); " - Topic" dropped; ISO durations.
        Assert.Equal(["IluRBvnYMoY", "khnokW3Mw24"], lib.Liked.Select(t => t.Id));
        var give = lib.Liked[0];
        Assert.Equal("Give Life Back to Music", give.Title);
        Assert.Equal("Daft Punk", give.Artists.Single().Name);
        Assert.Equal("UCtopic000000000000000", give.Artists.Single().Id);
        Assert.Equal(4 * 60 + 35, give.Duration);
        Assert.Null(give.Album);
        Assert.Equal("https://i.ytimg.com/vi/IluRBvnYMoY/hqdefault.jpg", give.Thumb);
        Assert.Equal("Daft Punk", lib.Liked[1].Artists.Single().Name); // "DaftPunkVEVO"

        // Artists come from the liked songs: "Daft Punk - Topic" and "DaftPunkVEVO" are one artist;
        // subscriptions (the tech channel, the jazz trio nobody liked a song of) are not used.
        var artist = Assert.Single(lib.Artists);
        Assert.Equal(("artist", "UCtopic000000000000000", "Daft Punk", "2 liked songs"), (artist.Kind, artist.Id, artist.Title, artist.Subtitle));
        Assert.Equal("https://yt3.ggpht.com/UCtopic000000000000000=s544-c-k-c0x00ffffff-no-rj", artist.Thumb);
        Assert.Equal("snippet", http.To("/youtube/v3/channels").Single().Query("part"));
        Assert.Empty(lib.Albums);
        Assert.Empty(lib.History);

        var pages = http.To("/youtube/v3/playlists");
        Assert.Equal(2, pages.Count);
        Assert.Equal("PAGE2", pages[1].Query("pageToken"));
        Assert.Equal("snippet,contentDetails", pages[0].Query("part"));
        Assert.Equal("50", pages[0].Query("maxResults"));
        Assert.All(http.To("/youtube/v3/"), r => Assert.Equal("ya29.t", r.Bearer));

        // Cached for a minute.
        await yt.Library();
        Assert.Equal(2, http.To("/youtube/v3/playlists").Count);
    }

    [Fact]
    public async Task Signed_in_home_has_liked_songs_playlists_and_artists()
    {
        var (yt, _) = Data(new FakeHttp(Library));
        var home = await yt.Home();
        Assert.Equal(["Liked songs", "Your playlists", "Artists"], home.Shelves.Select(s => s.Title));
        Assert.Equal(["liked", "playlists", "artists"], home.Shelves.Select(s => s.Kind));
        Assert.Equal("LM", home.Shelves[0].Open);
        var song = home.Shelves[0].Items[0];
        Assert.Equal(("song", "IluRBvnYMoY", "Daft Punk"), (song.Kind, song.Id, song.Subtitle));
        Assert.NotNull(song.Track);
        Assert.Equal(["PLroadtrip", "PLchill"], home.Shelves[1].Items.Select(c => c.Id));
    }

    [Fact]
    public async Task Private_playlists_load_items_and_fill_durations_in_batches()
    {
        var http = new FakeHttp(r =>
        {
            var path = r.Uri.AbsolutePath;
            if (r.Uri.Host == "oauth2.googleapis.com") return (HttpStatusCode.OK, TokenAnswer);
            if (path.EndsWith("/playlists")) return (HttpStatusCode.OK, List("playlist", null, PlaylistItem("PLmine", "Secret mix", 3)));
            if (path.EndsWith("/playlistItems"))
                return r.Query("pageToken") == ""
                    ? (HttpStatusCode.OK, List("playlistItem", "P2", PlItem("wU26xVT_vBU", "One More Time", "Daft Punk - Topic"), PlItem("deleted0001", "Deleted video", null)))
                    : (HttpStatusCode.OK, List("playlistItem", null, PlItem("khnokW3Mw24", "Instant Crush", "Daft Punk")));
            if (path.EndsWith("/videos"))
                return (HttpStatusCode.OK, List("video", null, Video("wU26xVT_vBU", "One More Time", "x", "PT5M21S"), Video("khnokW3Mw24", "Instant Crush", "x", "PT1H2M3S")));
            return (HttpStatusCode.NotFound, "{}");
        });
        var (yt, _) = Data(http);
        var page = await yt.Playlist("PLmine");
        Assert.Equal(("playlist", "VLPLmine", "Secret mix", "Lucas Music"), (page.Kind, page.Id, page.Title, page.Subtitle));
        Assert.Equal(["wU26xVT_vBU", "khnokW3Mw24"], page.Tracks.Select(t => t.Id)); // the deleted video is skipped
        Assert.Equal("Daft Punk", page.Tracks[0].Artists[0].Name);
        Assert.Equal(5 * 60 + 21, page.Tracks[0].Duration);
        Assert.Equal(3723, page.Tracks[1].Duration);
        Assert.Equal("PLmine", http.To("/playlists?").Single().Query("id"));
        var videos = http.To("/youtube/v3/videos").Single();
        Assert.Equal("wU26xVT_vBU,khnokW3Mw24", videos.Query("id"));
        Assert.Equal("contentDetails", videos.Query("part"));
    }

    [Fact]
    public async Task Liked_collection_serves_LM()
    {
        var (yt, _) = Data(new FakeHttp(Library));
        var page = await yt.LikedCollection("VLLM");
        Assert.Equal(("VLLM", "Liked music"), (page.Id, page.Title));
        Assert.Equal(2, page.Tracks.Length);
    }

    [Fact]
    public async Task A_401_refreshes_the_token_once_and_retries()
    {
        var tokens = 0;
        var http = new FakeHttp(r =>
        {
            if (r.Uri.Host == "oauth2.googleapis.com") return (HttpStatusCode.OK, "{\"access_token\":\"ya29.n" + ++tokens + "\",\"expires_in\":3600}");
            return r.Bearer == "ya29.n1" ? (HttpStatusCode.Unauthorized, "{\"error\":{\"code\":401}}") : Library(r);
        });
        var (yt, auth) = Data(http);
        Assert.Equal(2, (await yt.Playlists()).Length);
        Assert.Equal(2, tokens);
        Assert.Equal("signedIn", auth.State);
    }

    [Fact]
    public async Task A_second_401_marks_the_account_expired()
    {
        var http = new FakeHttp(r => r.Uri.Host == "oauth2.googleapis.com" ? (HttpStatusCode.OK, TokenAnswer) : (HttpStatusCode.Unauthorized, "{}"));
        var (yt, auth) = Data(http);
        var e = await Assert.ThrowsAsync<AccountException>(() => yt.Rating("IluRBvnYMoY"));
        Assert.Equal("expired", e.State);
        Assert.Equal("expired", auth.State);
        Assert.Equal(2, http.To("/youtube/v3/").Count);
    }

    [Fact]
    public async Task Quota_exceeded_is_its_own_error_and_does_not_expire_the_account()
    {
        var http = new FakeHttp(r => r.Uri.Host == "oauth2.googleapis.com" ? (HttpStatusCode.OK, TokenAnswer)
            : (HttpStatusCode.Forbidden, "{\"error\":{\"code\":403,\"message\":\"quota\",\"errors\":[{\"domain\":\"youtube.quota\",\"reason\":\"quotaExceeded\"}]}}"));
        var (yt, auth) = Data(http);
        await Assert.ThrowsAsync<QuotaException>(() => yt.Rating("IluRBvnYMoY"));
        await Assert.ThrowsAsync<QuotaException>(() => yt.Library()); // not swallowed as an empty section
        Assert.Equal("signedIn", auth.State);
    }

    [Fact]
    public async Task Not_signed_in_throws_before_any_call()
    {
        var http = new FakeHttp(Library);
        var auth = new GoogleAuth("id", "secret", dir.Path, new HttpClient(http), clock, new StringWriter());
        var yt = new YouTubeData(new HttpClient(http), auth, clock);
        await Assert.ThrowsAsync<AccountException>(() => yt.Library());
        await Assert.ThrowsAsync<AccountException>(() => yt.Rate("IluRBvnYMoY", "like"));
        Assert.Empty(http.Requests);
    }

    [Theory]
    [InlineData("like")]
    [InlineData("dislike")]
    [InlineData("none")]
    public async Task Rate_posts_videos_rate_with_the_rating(string rating)
    {
        var http = new FakeHttp(r => r.Uri.Host == "oauth2.googleapis.com" ? (HttpStatusCode.OK, TokenAnswer) : (HttpStatusCode.NoContent, ""));
        var (yt, _) = Data(http);
        await yt.Rate("IluRBvnYMoY", rating);
        var r = http.To("/youtube/v3/").Single();
        Assert.Equal("POST", r.Method);
        Assert.Equal("/youtube/v3/videos/rate", r.Path);
        Assert.Equal("IluRBvnYMoY", r.Query("id"));
        Assert.Equal(rating, r.Query("rating"));
        await Assert.ThrowsAsync<ArgumentException>(() => yt.Rate("IluRBvnYMoY", "love"));
    }

    [Fact]
    public async Task Rating_reads_get_rating()
    {
        var http = new FakeHttp(r => r.Uri.Host == "oauth2.googleapis.com" ? (HttpStatusCode.OK, TokenAnswer)
            : (HttpStatusCode.OK, "{\"kind\":\"youtube#videoGetRatingResponse\",\"items\":[{\"videoId\":\"" + r.Query("id") + "\",\"rating\":\"" + (r.Query("id") == "IluRBvnYMoY" ? "like" : "unspecified") + "\"}]}"));
        var (yt, _) = Data(http);
        Assert.Equal("like", await yt.Rating("IluRBvnYMoY"));
        Assert.Equal("none", await yt.Rating("khnokW3Mw24"));
        Assert.Equal("/youtube/v3/videos/getRating", http.To("/youtube/v3/")[0].Path);
    }

    [Fact]
    public async Task Add_to_playlist_inserts_a_playlist_item_with_the_bare_id()
    {
        var http = new FakeHttp(r => r.Uri.Host == "oauth2.googleapis.com" ? (HttpStatusCode.OK, TokenAnswer) : (HttpStatusCode.OK, "{\"kind\":\"youtube#playlistItem\",\"id\":\"x\"}"));
        var (yt, _) = Data(http);
        await yt.AddToPlaylist("VLPLroadtrip", "IluRBvnYMoY");
        var r = http.To("/youtube/v3/").Single();
        Assert.Equal("POST", r.Method);
        Assert.Equal("/youtube/v3/playlistItems", r.Path);
        Assert.Equal("snippet", r.Query("part"));
        using var body = JsonDocument.Parse(r.Body);
        var s = body.RootElement.GetProperty("snippet");
        Assert.Equal("PLroadtrip", s.GetProperty("playlistId").GetString());
        Assert.Equal("youtube#video", s.GetProperty("resourceId").GetProperty("kind").GetString());
        Assert.Equal("IluRBvnYMoY", s.GetProperty("resourceId").GetProperty("videoId").GetString());
    }

    [Fact]
    public async Task Create_playlist_is_private_then_adds_the_song()
    {
        var http = new FakeHttp(r => r.Uri.Host == "oauth2.googleapis.com" ? (HttpStatusCode.OK, TokenAnswer)
            : r.Path.EndsWith("/playlists") ? (HttpStatusCode.OK, "{\"kind\":\"youtube#playlist\",\"id\":\"PLnew\"}") : (HttpStatusCode.OK, "{}"));
        var (yt, _) = Data(http);
        Assert.Equal("PLnew", await yt.CreatePlaylist("Mine \"x\"", "IluRBvnYMoY"));
        var calls = http.To("/youtube/v3/");
        Assert.Equal(2, calls.Count);
        Assert.Equal("snippet,status", calls[0].Query("part"));
        using var body = JsonDocument.Parse(calls[0].Body);
        Assert.Equal("Mine \"x\"", body.RootElement.GetProperty("snippet").GetProperty("title").GetString());
        Assert.Equal("private", body.RootElement.GetProperty("status").GetProperty("privacyStatus").GetString());
        Assert.Equal("/youtube/v3/playlistItems", calls[1].Path);
        Assert.Contains("PLnew", calls[1].Body);
    }

    [Fact]
    public async Task Writes_forget_the_cached_lists()
    {
        var http = new FakeHttp(r => r.Method == "POST" && r.Uri.Host != "oauth2.googleapis.com" ? (HttpStatusCode.NoContent, "") : Library(r));
        var (yt, _) = Data(http);
        await yt.Liked();
        await yt.Rate("IluRBvnYMoY", "like");
        await yt.Liked();
        Assert.Equal(2, http.To("myRating=like").Count);
    }

    [Fact]
    public async Task Addable_playlists_check_contains_for_small_libraries()
    {
        var http = new FakeHttp(r =>
        {
            if (r.Path.EndsWith("/playlistItems"))
                return (HttpStatusCode.OK, r.Query("playlistId") == "PLroadtrip" ? List("playlistItem", null, "{\"id\":\"pli\"}") : List("playlistItem", null));
            return Library(r);
        });
        var (yt, _) = Data(http);
        var options = (await yt.AddablePlaylists("IluRBvnYMoY")).Playlists;
        Assert.Equal(["PLroadtrip", "PLchill"], options.Select(o => o.Id));
        Assert.True(options[0].Contains);
        Assert.False(options[1].Contains);
        Assert.All(http.To("/playlistItems"), r => Assert.Equal("IluRBvnYMoY", r.Query("videoId")));
    }

    [Theory]
    [InlineData("PT4M36S", 276)]
    [InlineData("PT1H2M3S", 3723)]
    [InlineData("PT45S", 45)]
    [InlineData("PT3M", 180)]
    [InlineData("P1DT1S", 86401)]
    [InlineData("P0D", 0)]
    [InlineData("", 0)]
    [InlineData("4:36", 0)]
    public void Iso_durations(string iso, int seconds) => Assert.Equal(seconds, YouTubeData.Seconds(iso));

    [Theory]
    [InlineData("Daft Punk - Topic", "Daft Punk")]
    [InlineData("Daft Punk", "Daft Punk")]
    [InlineData("Topic", "Topic")]
    public void Topic_suffix_is_dropped(string channel, string name) => Assert.Equal(name, YouTubeData.Artist(channel));

    [Fact]
    public void Mappers_never_throw_on_empty_items()
    {
        var empty = JsonDocument.Parse("{}").RootElement;
        Assert.Null(YouTubeData.VideoTrack(empty));
        Assert.Null(YouTubeData.PlaylistItemTrack(empty));
        Assert.Null(YouTubeData.PlaylistCard(empty));
        Assert.Null(YouTubeData.SubscriptionCard(empty));
        Assert.Equal("", YouTubeData.Thumb(empty));
    }
}
