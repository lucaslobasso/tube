using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Tube.Server.Tests;

/// <summary>A clock the tests move by hand.</summary>
sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now = start;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Answers InnerTube calls from a function and records every request (no network).</summary>
sealed class FakeHttp(Func<FakeHttp.Req, (HttpStatusCode, string)> answer) : HttpMessageHandler
{
    public sealed record Req(string Url, Dictionary<string, string> Headers, string Body)
    {
        public JsonElement Json => JsonDocument.Parse(Body).RootElement;
        public string Endpoint => new Uri(Url).AbsolutePath["/youtubei/v1/".Length..];
        public string BrowseId => Json.TryGetProperty("browseId", out var b) ? b.GetString() ?? "" : "";
    }

    public readonly List<Req> Requests = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        var req = new Req(request.RequestUri!.ToString(), headers, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
        lock (Requests) Requests.Add(req);
        var (status, body) = answer(req);
        return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}

public class AccountTests : IDisposable
{
    const string Cookies = """
        # Netscape HTTP Cookie File
        # This is a generated file! Do not edit.

        .youtube.com	TRUE	/	TRUE	1795000000	SAPISID	AbC-sapisid/xyz
        #HttpOnly_.youtube.com	TRUE	/	TRUE	1795000000	SID	sid-value
        .youtube.com	TRUE	/	TRUE	1795000000	__Secure-3PAPISID	three
        music.youtube.com	FALSE	/	FALSE	1795000000	PREF	f6=40000000
        .google.com	TRUE	/	TRUE	1795000000	SAPISID	from-google
        .youtube.com	TRUE	/	TRUE	1795000000	SID	sid-newer
        broken line
        """;

    readonly string dir = Path.Combine(Path.GetTempPath(), "tube-tests-" + Guid.NewGuid().ToString("N"));
    readonly string file;
    readonly ManualClock clock = new(DateTimeOffset.FromUnixTimeSeconds(1700000000));

    public AccountTests()
    {
        Directory.CreateDirectory(dir);
        file = Path.Combine(dir, "cookies.txt");
    }

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch { /* temp */ }
    }

    static Options Opts() => Options.From(new ConfigurationBuilder().Build());

    Account SignedIn()
    {
        File.WriteAllText(file, Cookies);
        return new Account(file, clock);
    }

    // ---- cookies and SAPISIDHASH -----------------------------------------------------------------

    [Fact]
    public void Sapisidhash_is_sha1_of_time_sapisid_and_origin()
    {
        Assert.Equal("SAPISIDHASH 1700000000_a3df582794e59e4e2dbe548fa5e4a54bf3a584a9", Account.SapisidHash(1700000000, "AbC-sapisid/xyz"));
        Assert.Equal("SAPISIDHASH 1700000000_a3df582794e59e4e2dbe548fa5e4a54bf3a584a9", Account.SapisidHash(1700000000, "AbC-sapisid/xyz", "https://music.youtube.com"));
    }

    [Fact]
    public void Netscape_keeps_only_youtube_cookies_and_the_last_duplicate()
    {
        var c = Account.Netscape(Cookies);
        Assert.Equal(["SAPISID", "__Secure-3PAPISID", "PREF", "SID"], c.Select(x => x.Name));
        Assert.Equal("AbC-sapisid/xyz", c.First(x => x.Name == "SAPISID").Value);
        Assert.Equal("sid-newer", c.First(x => x.Name == "SID").Value);
        var s = Account.FromCookies(c)!;
        Assert.Equal("AbC-sapisid/xyz", s.Sapisid);
        Assert.Equal("SAPISID=AbC-sapisid/xyz; __Secure-3PAPISID=three; PREF=f6=40000000; SID=sid-newer", s.Cookie);
    }

    [Fact]
    public void Session_falls_back_to_secure_3papisid_and_needs_one()
    {
        Assert.Equal("three", Account.FromCookies([("__Secure-3PAPISID", "three"), ("SID", "x")])!.Sapisid);
        Assert.Null(Account.FromCookies([("SID", "x")]));
        Assert.Null(Account.FromCookies(Account.Netscape("# empty\n")));
    }

    [Fact]
    public void Account_states_and_reload_on_file_change()
    {
        Assert.Equal("anonymous", new Account(null).State);
        Assert.False(new Account(null).SignedIn);

        var a = new Account(file, clock);
        Assert.Equal("anonymous", a.State); // configured, but there is no file (yet)
        Assert.Null(a.CookiesFile);

        File.WriteAllText(file, "# Netscape HTTP Cookie File\n.youtube.com\tTRUE\t/\tTRUE\t0\tPREF\tx\n");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-1));
        clock.Now = clock.Now.AddSeconds(3);
        Assert.Equal("expired", a.State); // a file without a sign-in (signed out when exported)

        File.WriteAllText(file, Cookies);
        clock.Now = clock.Now.AddSeconds(3);
        Assert.Equal("signedIn", a.State);
        Assert.Equal(file, a.CookiesFile);

        a.MarkExpired();
        Assert.Equal("expired", a.State);
        Assert.False(a.SignedIn);

        // Refreshing the file gives the new cookies a fresh chance, without a restart.
        File.WriteAllText(file, Cookies.Replace("AbC-sapisid/xyz", "fresh"));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        clock.Now = clock.Now.AddSeconds(3);
        Assert.Equal("signedIn", a.State);
        Assert.Equal("fresh", a.Session!.Sapisid);
    }

    // ---- signed-in InnerTube calls -------------------------------------------------------------------

    static string Home(bool? loggedIn) =>
        "{\"responseContext\":{\"visitorData\":\"" + (loggedIn == true ? "acct-visitor" : "anon-visitor") + "\"" +
        (loggedIn is null ? "" : ",\"serviceTrackingParams\":[{\"service\":\"GFEEDBACK\",\"params\":[{\"key\":\"logged_in\",\"value\":\"" + (loggedIn.Value ? "1" : "0") + "\"}]}]") +
        "},\"contents\":{\"singleColumnBrowseResultsRenderer\":{\"tabs\":[{\"tabRenderer\":{\"content\":{\"sectionListRenderer\":{\"contents\":[" +
        "{\"musicCarouselShelfRenderer\":{\"header\":{\"musicCarouselShelfBasicHeaderRenderer\":{\"title\":{\"runs\":[{\"text\":\"" + (loggedIn == true ? "Listen again" : "Trending") + "\"}]}}}," +
        "\"contents\":[{\"musicTwoRowItemRenderer\":{\"title\":{\"runs\":[{\"text\":\"Mix\"}]},\"navigationEndpoint\":{\"browseEndpoint\":{\"browseId\":\"VLRDCLAK5uy\"}}}}]}}]}}}}]}}}";

    [Fact]
    public async Task Signed_in_calls_carry_cookie_sapisidhash_and_authuser()
    {
        var http = new FakeHttp(_ => (HttpStatusCode.OK, Home(true)));
        var music = new Music(new HttpClient(http), Opts(), SignedIn());
        var home = await music.Home();
        Assert.Equal("Listen again", home.Shelves[0].Title);
        var r = http.Requests[0];
        Assert.Equal("SAPISID=AbC-sapisid/xyz; __Secure-3PAPISID=three; PREF=f6=40000000; SID=sid-newer", r.Headers["Cookie"]);
        Assert.Equal("SAPISIDHASH 1700000000_a3df582794e59e4e2dbe548fa5e4a54bf3a584a9", r.Headers["Authorization"]);
        Assert.Equal("0", r.Headers["X-Goog-AuthUser"]);
        Assert.Equal("https://music.youtube.com", r.Headers["X-Origin"]);
        Assert.Equal("signedIn", music.Account.State);
    }

    [Fact]
    public async Task Anonymous_calls_carry_no_account_headers()
    {
        var http = new FakeHttp(_ => (HttpStatusCode.OK, Home(null)));
        var music = new Music(new HttpClient(http), Opts());
        await music.Home();
        Assert.False(http.Requests[0].Headers.ContainsKey("Cookie"));
        Assert.False(http.Requests[0].Headers.ContainsKey("Authorization"));
        Assert.Equal("anonymous", music.Account.State);
        await Assert.ThrowsAsync<AccountException>(() => music.Library());
    }

    [Fact]
    public async Task A_logged_out_answer_falls_back_to_anonymous_and_reports_expired()
    {
        var http = new FakeHttp(r => (HttpStatusCode.OK, Home(r.Headers.ContainsKey("Cookie") ? false : null)));
        var music = new Music(new HttpClient(http), Opts(), SignedIn());
        var home = await music.Home();
        Assert.Equal("Trending", home.Shelves[0].Title);
        Assert.Equal(2, http.Requests.Count);
        Assert.True(http.Requests[0].Headers.ContainsKey("Cookie"));
        Assert.False(http.Requests[1].Headers.ContainsKey("Cookie"));
        Assert.Equal("expired", music.Account.State);
        Assert.Equal("n|", music.Scope);
        // Account-only calls now refuse instead of falling back.
        var e = await Assert.ThrowsAsync<AccountException>(() => music.Library());
        Assert.Equal("expired", e.State);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_refused_sign_in_falls_back_to_anonymous(HttpStatusCode refused)
    {
        var http = new FakeHttp(r => r.Headers.ContainsKey("Cookie") ? (refused, "{}") : (HttpStatusCode.OK, Home(null)));
        var music = new Music(new HttpClient(http), Opts(), SignedIn());
        Assert.Equal("Trending", (await music.Home()).Shelves[0].Title);
        Assert.Equal("expired", music.Account.State);
    }

    [Fact]
    public async Task Signed_in_and_anonymous_results_are_cached_apart()
    {
        var http = new FakeHttp(r => (HttpStatusCode.OK, Home(r.Headers.ContainsKey("Cookie") ? true : null)));
        var account = SignedIn();
        var music = new Music(new HttpClient(http), Opts(), account);
        Assert.Equal("a|", music.Scope);
        Assert.Equal("Listen again", (await music.Home()).Shelves[0].Title);
        account.MarkExpired();
        Assert.Equal("n|", music.Scope);
        Assert.Equal("Trending", (await music.Home()).Shelves[0].Title);
        account.MarkOk();
        Assert.Equal("Listen again", (await music.Home()).Shelves[0].Title);
        Assert.Equal(2, http.Requests.Count); // the third came from the signed-in cache entry
    }

    [Fact]
    public async Task The_account_keeps_its_own_visitor_id()
    {
        var http = new FakeHttp(r => (HttpStatusCode.OK, Home(r.Headers.ContainsKey("Cookie") ? true : null)));
        var account = SignedIn();
        var music = new Music(new HttpClient(http), Opts(), account);
        await music.Home();
        account.MarkExpired();
        await music.Home();
        await music.Search("x"); // anonymous: sends the anonymous visitor id
        Assert.Contains(http.Requests.Skip(2), r => r.Headers.TryGetValue("X-Goog-Visitor-Id", out var v) && v == "anon-visitor");
        Assert.DoesNotContain(http.Requests, r => !r.Headers.ContainsKey("Cookie") && r.Headers.TryGetValue("X-Goog-Visitor-Id", out var v) && v == "acct-visitor");
    }

    // ---- library -----------------------------------------------------------------------------------

    const string Ok = "\"responseContext\":{\"serviceTrackingParams\":[{\"params\":[{\"key\":\"logged_in\",\"value\":\"1\"}]}]}";

    static string Page(string sections) =>
        "{" + Ok + ",\"contents\":{\"singleColumnBrowseResultsRenderer\":{\"tabs\":[{\"tabRenderer\":{\"content\":{\"sectionListRenderer\":{\"contents\":[" + sections + "]}}}}]}}}";

    static string Song(string id, string title) =>
        "{\"musicResponsiveListItemRenderer\":{\"playlistItemData\":{\"videoId\":\"" + id + "\"},\"flexColumns\":[" +
        "{\"musicResponsiveListItemFlexColumnRenderer\":{\"text\":{\"runs\":[{\"text\":\"" + title + "\"}]}}}," +
        "{\"musicResponsiveListItemFlexColumnRenderer\":{\"text\":{\"runs\":[{\"text\":\"Daft Punk\",\"navigationEndpoint\":{\"browseEndpoint\":{\"browseId\":\"UCRr1xG_2WIDs18a6cIiCxeA\"}}}]}}}]," +
        "\"fixedColumns\":[{\"musicResponsiveListItemFixedColumnRenderer\":{\"text\":{\"runs\":[{\"text\":\"4:36\"}]}}}]}}";

    static string Tile(string browseId, string title, string pageType) =>
        "{\"musicTwoRowItemRenderer\":{\"title\":{\"runs\":[{\"text\":\"" + title + "\"}]},\"subtitle\":{\"runs\":[{\"text\":\"You\"}]}," +
        "\"navigationEndpoint\":{\"browseEndpoint\":{\"browseId\":\"" + browseId + "\",\"browseEndpointContextSupportedConfigs\":{\"browseEndpointContextMusicConfig\":{\"pageType\":\"" + pageType + "\"}}}}}}";

    const string NewPlaylistTile = "{\"musicTwoRowItemRenderer\":{\"title\":{\"runs\":[{\"text\":\"New playlist\"}]},\"navigationEndpoint\":{\"createPlaylistEndpoint\":{}}}}";

    static string ArtistRow(string browseId, string name) =>
        "{\"musicResponsiveListItemRenderer\":{\"flexColumns\":[{\"musicResponsiveListItemFlexColumnRenderer\":{\"text\":{\"runs\":[{\"text\":\"" + name + "\"}]}}}," +
        "{\"musicResponsiveListItemFlexColumnRenderer\":{\"text\":{\"runs\":[{\"text\":\"12 songs\"}]}}}]," +
        "\"navigationEndpoint\":{\"browseEndpoint\":{\"browseId\":\"" + browseId + "\",\"browseEndpointContextSupportedConfigs\":{\"browseEndpointContextMusicConfig\":{\"pageType\":\"MUSIC_PAGE_TYPE_LIBRARY_ARTIST\"}}}}}}";

    static (HttpStatusCode, string) LibraryAnswer(FakeHttp.Req r) => r.BrowseId switch
    {
        "FEmusic_liked_playlists" => (HttpStatusCode.OK, Page("{\"gridRenderer\":{\"items\":[" + NewPlaylistTile + "," +
            Tile("VLLM", "Liked Music", "MUSIC_PAGE_TYPE_PLAYLIST") + "," + Tile("VLPLabc123", "Road trip", "MUSIC_PAGE_TYPE_PLAYLIST") + "]}}")),
        "FEmusic_liked_videos" => (HttpStatusCode.OK, Page("{\"musicShelfRenderer\":{\"contents\":[" + Song("IluRBvnYMoY", "Give Life Back to Music") + "," + Song("khnokW3Mw24", "Instant Crush") + "]}}")),
        "FEmusic_liked_albums" => (HttpStatusCode.OK, Page("{\"gridRenderer\":{\"items\":[" + Tile("MPREb_K8qWMWVqXGi", "Random Access Memories", "MUSIC_PAGE_TYPE_ALBUM") + "]}}")),
        "FEmusic_library_corpus_track_artists" => (HttpStatusCode.OK, Page("{\"musicShelfRenderer\":{\"contents\":[" + ArtistRow("MPLAUCRr1xG_2WIDs18a6cIiCxeA", "Daft Punk") + "]}}")),
        // History: shelves per day, one of them inside an item section.
        "FEmusic_history" => (HttpStatusCode.OK, Page("{\"musicShelfRenderer\":{\"title\":{\"runs\":[{\"text\":\"Today\"}]},\"contents\":[" + Song("wU26xVT_vBU", "One More Time") + "]}}," +
            "{\"itemSectionRenderer\":{\"contents\":[{\"musicShelfRenderer\":{\"contents\":[" + Song("IluRBvnYMoY", "Give Life Back to Music") + "]}}]}}")),
        _ => (HttpStatusCode.NotFound, "{}"),
    };

    [Fact]
    public async Task Library_parses_every_section()
    {
        var http = new FakeHttp(LibraryAnswer);
        var music = new Music(new HttpClient(http), Opts(), SignedIn());
        var lib = await music.Library();
        Assert.Equal(["VLLM", "VLPLabc123"], lib.Playlists.Select(c => c.Id));
        Assert.Equal(["IluRBvnYMoY", "khnokW3Mw24"], lib.Liked.Select(t => t.Id));
        Assert.Equal(4 * 60 + 36, lib.Liked[0].Duration);
        Assert.Equal("Daft Punk", lib.Liked[0].Artists[0].Name);
        Assert.Equal("MPREb_K8qWMWVqXGi", Assert.Single(lib.Albums).Id);
        var artist = Assert.Single(lib.Artists);
        Assert.Equal("UCRr1xG_2WIDs18a6cIiCxeA", artist.Id); // MPLA prefix dropped: the public artist page
        Assert.Equal("artist", artist.Kind);
        Assert.Equal(["wU26xVT_vBU", "IluRBvnYMoY"], lib.History.Select(t => t.Id));
        Assert.All(http.Requests, r => Assert.True(r.Headers.ContainsKey("Authorization")));
    }

    [Fact]
    public async Task Library_tolerates_missing_sections()
    {
        var http = new FakeHttp(r => r.BrowseId == "FEmusic_liked_videos" ? LibraryAnswer(r) : (HttpStatusCode.InternalServerError, "{}"));
        var lib = await new Music(new HttpClient(http), Opts(), SignedIn()).Library();
        Assert.Equal(2, lib.Liked.Length);
        Assert.Empty(lib.Playlists);
        Assert.Empty(lib.History);
        Assert.Empty(Parse.LibraryCards(JsonDocument.Parse("{}").RootElement));
    }

    // ---- like, add to playlist, create -------------------------------------------------------------

    [Theory]
    [InlineData("like", "like/like")]
    [InlineData("dislike", "like/dislike")]
    [InlineData("none", "like/removelike")]
    public async Task Rate_posts_the_right_endpoint_and_target(string rating, string endpoint)
    {
        var http = new FakeHttp(_ => (HttpStatusCode.OK, "{" + Ok + "}"));
        await new Music(new HttpClient(http), Opts(), SignedIn()).Rate("IluRBvnYMoY", rating);
        var r = Assert.Single(http.Requests);
        Assert.Equal(endpoint, r.Endpoint);
        Assert.Equal("IluRBvnYMoY", r.Json.GetProperty("target").GetProperty("videoId").GetString());
        Assert.Equal("WEB_REMIX", r.Json.GetProperty("context").GetProperty("client").GetProperty("clientName").GetString());
        Assert.StartsWith("SAPISIDHASH ", r.Headers["Authorization"]);
        Assert.Null(Music.RateEndpoint("love"));
    }

    [Fact]
    public async Task Rate_without_an_account_is_refused_and_sends_nothing()
    {
        var http = new FakeHttp(_ => (HttpStatusCode.OK, "{}"));
        await Assert.ThrowsAsync<AccountException>(() => new Music(new HttpClient(http), Opts()).Rate("IluRBvnYMoY", "like"));
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task Add_to_playlist_sends_edit_playlist_with_the_bare_id()
    {
        var http = new FakeHttp(_ => (HttpStatusCode.OK, "{" + Ok + ",\"status\":\"STATUS_SUCCEEDED\"}"));
        await new Music(new HttpClient(http), Opts(), SignedIn()).AddToPlaylist("VLPLabc123", "IluRBvnYMoY");
        var r = Assert.Single(http.Requests);
        Assert.Equal("browse/edit_playlist", r.Endpoint);
        Assert.Equal("PLabc123", r.Json.GetProperty("playlistId").GetString());
        var action = r.Json.GetProperty("actions")[0];
        Assert.Equal("ACTION_ADD_VIDEO", action.GetProperty("action").GetString());
        Assert.Equal("IluRBvnYMoY", action.GetProperty("addedVideoId").GetString());
    }

    [Fact]
    public async Task Add_to_playlist_reports_a_failed_status()
    {
        var http = new FakeHttp(_ => (HttpStatusCode.OK, "{" + Ok + ",\"status\":\"STATUS_FAILED\"}"));
        await Assert.ThrowsAsync<UpstreamException>(() => new Music(new HttpClient(http), Opts(), SignedIn()).AddToPlaylist("PLabc123", "IluRBvnYMoY"));
    }

    [Fact]
    public async Task Create_playlist_is_private_and_returns_the_id()
    {
        var http = new FakeHttp(_ => (HttpStatusCode.OK, "{" + Ok + ",\"playlistId\":\"PLnew\"}"));
        var id = await new Music(new HttpClient(http), Opts(), SignedIn()).CreatePlaylist("Mine \"x\"", "IluRBvnYMoY");
        Assert.Equal("PLnew", id);
        var r = Assert.Single(http.Requests);
        Assert.Equal("playlist/create", r.Endpoint);
        Assert.Equal("Mine \"x\"", r.Json.GetProperty("title").GetString());
        Assert.Equal("PRIVATE", r.Json.GetProperty("privacyStatus").GetString());
        Assert.Equal("IluRBvnYMoY", r.Json.GetProperty("videoIds")[0].GetString());
    }

    [Fact]
    public async Task Addable_playlists_and_like_status_and_account_name_parse()
    {
        var http = new FakeHttp(r => r.Endpoint switch
        {
            "playlist/get_add_to_playlist" => (HttpStatusCode.OK, "{" + Ok + ",\"contents\":[{\"addToPlaylistRenderer\":{\"playlists\":[" +
                "{\"playlistAddToOptionRenderer\":{\"playlistId\":\"WL\",\"title\":{\"runs\":[{\"text\":\"Watch later\"}]}}}," +
                "{\"playlistAddToOptionRenderer\":{\"playlistId\":\"PLabc123\",\"title\":{\"runs\":[{\"text\":\"Road trip\"}]},\"containsSelectedVideos\":\"ALL\"}}," +
                "{\"playlistAddToOptionRenderer\":{\"playlistId\":\"PLdef\",\"title\":{\"simpleText\":\"Chill\"},\"containsSelectedVideos\":\"NONE\"}}]}}]}"),
            "next" => (HttpStatusCode.OK, "{" + Ok + ",\"playerOverlays\":{\"playerOverlayRenderer\":{\"actions\":[{\"likeButtonRenderer\":{\"likeStatus\":\"LIKE\"}}]}}}"),
            "account/account_menu" => (HttpStatusCode.OK, "{" + Ok + ",\"actions\":[{\"openPopupAction\":{\"popup\":{\"multiPageMenuRenderer\":{\"header\":{\"activeAccountHeaderRenderer\":{\"accountName\":{\"runs\":[{\"text\":\"Lucas\"}]}}}}}}}]}"),
            _ => (HttpStatusCode.NotFound, "{}"),
        });
        var music = new Music(new HttpClient(http), Opts(), SignedIn());
        var options = (await music.AddablePlaylists("IluRBvnYMoY")).Playlists;
        Assert.Equal(["PLabc123", "PLdef"], options.Select(o => o.Id));
        Assert.True(options[0].Contains);
        Assert.False(options[1].Contains);
        Assert.Equal("Chill", options[1].Title);
        Assert.Equal("like", await music.LikeStatus("IluRBvnYMoY"));
        Assert.Equal("Lucas", await music.AccountName());
        Assert.Equal("none", Parse.LikeStatus(JsonDocument.Parse("{}").RootElement));
        Assert.Null(await new Music(new HttpClient(http), Opts()).AccountName());
    }

    [Fact]
    public void Logged_out_needs_an_explicit_zero()
    {
        Assert.False(Parse.LoggedOut(JsonDocument.Parse("{}").RootElement));
        Assert.False(Parse.LoggedOut(JsonDocument.Parse("{" + Ok + "}").RootElement));
        Assert.True(Parse.LoggedOut(JsonDocument.Parse("{\"responseContext\":{\"serviceTrackingParams\":[{\"params\":[{\"key\":\"e\",\"value\":\"1\"},{\"key\":\"logged_in\",\"value\":\"0\"}]}]}}").RootElement));
    }

    // ---- POST guard, audio ------------------------------------------------------------------------

    [Theory]
    [InlineData("", true)]
    [InlineData("null", true)]
    [InlineData("http://192.168.1.20:7336", true)]
    [InlineData("http://localhost:5173", true)]
    [InlineData("https://evil.example", false)]
    [InlineData("http://192.168.1.20:7336.evil.example", false)]
    public void Posts_only_come_from_this_server_the_tv_app_or_a_local_dev_server(string origin, bool ok) =>
        Assert.Equal(ok, Post.Allowed(origin, "http://192.168.1.20:7336"));

    [Fact]
    public void In_process_audio_passes_cookies_only_when_signed_in_and_caches_apart()
    {
        var signed = Resolver.Args("IluRBvnYMoY", "default", false, cookies: "/tmp/copy.txt");
        Assert.Equal("/tmp/copy.txt", signed[signed.IndexOf("--cookies") + 1]);
        Assert.True(signed.IndexOf("--cookies") < signed.IndexOf("--"));
        Assert.DoesNotContain("--cookies", Resolver.Args("IluRBvnYMoY", "default", false));
        Assert.NotEqual(Resolver.Key("IluRBvnYMoY", false, true), Resolver.Key("IluRBvnYMoY", false, false));
        Assert.NotEqual(Resolver.Key("IluRBvnYMoY", true, true), Resolver.Key("IluRBvnYMoY", false, true));
        Assert.Equal("IluRBvnYMoY", Resolver.Key("IluRBvnYMoY", false));
    }

    [Fact]
    public void Remote_audio_sends_the_account_header_only_when_signed_in_with_a_token()
    {
        var account = SignedIn();
        using (var req = new RemoteResolver("http://r:7340", "tok", "acct-secret", account).RequestFor("stream/x"))
        {
            Assert.Equal("acct-secret", req.Headers.GetValues("X-Resolver-Account").Single());
            Assert.Equal("tok", req.Headers.GetValues("X-Resolver-Token").Single());
        }
        using (var req = new RemoteResolver("http://r:7340", null, null, account).RequestFor("stream/x"))
            Assert.False(req.Headers.Contains("X-Resolver-Account"));
        using (var req = new RemoteResolver("http://r:7340", null, "acct-secret", new Account(null)).RequestFor("stream/x"))
            Assert.False(req.Headers.Contains("X-Resolver-Account"));
        account.MarkExpired();
        using (var req = new RemoteResolver("http://r:7340", null, "acct-secret", account).RequestFor("stream/x"))
            Assert.False(req.Headers.Contains("X-Resolver-Account"));
    }
}
