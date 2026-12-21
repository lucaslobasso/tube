using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Tube.Server.Tests;

/// <summary>The real host with fake Google / YouTube answers: home per sign-in state, the account routes.</summary>
public class AccountApiTests : IDisposable
{
    readonly TubeApp app = new();
    readonly TempDir dir = new();

    public void Dispose()
    {
        app.Dispose();
        dir.Dispose();
    }

    const string AnonHome =
        "{\"responseContext\":{\"visitorData\":\"v\"},\"contents\":{\"singleColumnBrowseResultsRenderer\":{\"tabs\":[{\"tabRenderer\":{\"content\":{\"sectionListRenderer\":{\"contents\":[" +
        "{\"musicCarouselShelfRenderer\":{\"header\":{\"musicCarouselShelfBasicHeaderRenderer\":{\"title\":{\"runs\":[{\"text\":\"Trending\"}]}}}," +
        "\"contents\":[{\"musicTwoRowItemRenderer\":{\"title\":{\"runs\":[{\"text\":\"Mix\"}]},\"navigationEndpoint\":{\"browseEndpoint\":{\"browseId\":\"VLRDCLAK5uy\"}}}}]}}]}}}}]}}}";

    // The TV client's saved albums (AlbumLibrary): one album whose page cannot be found, so it opens as its audio playlist.
    const string SavedAlbums =
        "{\"contents\":{\"tvBrowseRenderer\":{\"content\":{\"tvSecondaryNavRenderer\":{\"sections\":[{\"tvSecondaryNavSectionRenderer\":{\"tabs\":[{\"tabRenderer\":{\"selected\":true," +
        "\"content\":{\"tvSurfaceContentRenderer\":{\"content\":{\"gridRenderer\":{\"items\":[{\"tileRenderer\":{\"metadata\":{\"tileMetadataRenderer\":{\"title\":{\"simpleText\":\"Discovery\"}}}," +
        "\"onSelectCommand\":{\"browseEndpoint\":{\"browseId\":\"VLOLAK5uy_saved000000000000000000000000000\"}}}}]}}}}}}]}}]}}}}}";

    static (HttpStatusCode, string) Google(FakeHttp.Req r)
    {
        if (r.Uri.Host == "oauth2.googleapis.com")
            return r.Path == "/device/code"
                ? (HttpStatusCode.OK, "{\"device_code\":\"dc\",\"user_code\":\"ABCD-EFGH\",\"verification_url\":\"https://www.google.com/device\",\"expires_in\":1800,\"interval\":5}")
                : (HttpStatusCode.OK, "{\"access_token\":\"ya29.t\",\"expires_in\":3600}");
        return r.Path switch
        {
            "/youtube/v3/videos" => (HttpStatusCode.OK, "{\"items\":[{\"id\":\"IluRBvnYMoY\",\"snippet\":{\"title\":\"Give Life Back to Music\",\"channelId\":\"UCRr1xG_2WIDs18a6cIiCxeA\",\"channelTitle\":\"Daft Punk - Topic\",\"categoryId\":\"10\"},\"contentDetails\":{\"duration\":\"PT4M35S\"}}]}"),
            "/youtube/v3/playlists" => (HttpStatusCode.OK, "{\"items\":[{\"id\":\"PLroadtrip\",\"snippet\":{\"title\":\"Road trip\"},\"contentDetails\":{\"itemCount\":3}}]}"),
            "/youtube/v3/subscriptions" => (HttpStatusCode.OK, "{\"items\":[{\"snippet\":{\"title\":\"Daft Punk\",\"resourceId\":{\"channelId\":\"UCRr1xG_2WIDs18a6cIiCxeA\"}}}]}"),
            "/youtube/v3/playlistItems" => (HttpStatusCode.OK, "{\"items\":[{\"contentDetails\":{\"videoId\":\"khnokW3Mw24\"}}]}"),
            "/youtubei/v1/browse" => (HttpStatusCode.OK, SavedAlbums),
            "/youtube/v3/channels" => (HttpStatusCode.OK, "{\"items\":[{\"id\":\"UCRr1xG_2WIDs18a6cIiCxeA\",\"snippet\":{\"title\":\"Daft Punk\"},\"topicDetails\":{\"topicCategories\":[\"https://en.wikipedia.org/wiki/Electronic_music\"]}}]}"),
            _ => (HttpStatusCode.NotFound, "{}"),
        };
    }

    /// <summary>A client whose server has Google sign-in configured (or not) and the given stored sign-in.</summary>
    (HttpClient client, FakeHttp music) Client(bool configured)
    {
        var music = new FakeHttp(_ => (HttpStatusCode.OK, AnonHome));
        var google = new HttpClient(new FakeHttp(Google));
        var auth = new GoogleAuth(configured ? "id" : null, configured ? "secret" : null, dir.Path, google, null, new StringWriter(),
            (_, ct) => Task.Delay(Timeout.Infinite, ct));
        var client = app.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<GoogleAuth>();
            s.RemoveAll<YouTubeData>();
            s.RemoveAll<Music>();
            s.RemoveAll<AlbumLibrary>();
            s.RemoveAll<RecentStore>();
            s.AddSingleton(auth);
            s.AddSingleton(new YouTubeData(google, auth));
            s.AddSingleton(sp => new Music(new HttpClient(music), sp.GetRequiredService<Options>()));
            s.AddSingleton(sp => new AlbumLibrary(google, auth, sp.GetRequiredService<Music>(), sp.GetRequiredService<Options>()));
            s.AddSingleton(new RecentStore(dir.Path));
        })).CreateClient();
        return (client, music);
    }

    static async Task<JsonElement> Json(HttpResponseMessage res) => JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;

    static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    [Fact]
    public async Task Home_without_google_sign_in_configured_is_the_anonymous_feed()
    {
        var (client, music) = Client(configured: false);
        var home = await Json(await client.GetAsync("/api/home"));
        Assert.Equal("Trending", home.GetProperty("shelves")[0].GetProperty("title").GetString());
        Assert.NotEmpty(music.Requests);
    }

    [Theory]
    [InlineData(false, false)] // anonymous
    [InlineData(true, true)]   // expired
    public async Task Home_with_sign_in_configured_but_not_signed_in_is_empty(bool stored, bool expired)
    {
        if (stored) dir.SignedIn(expired: expired);
        var (client, music) = Client(configured: true);
        var res = await client.GetAsync("/api/home");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(0, (await Json(res)).GetProperty("shelves").GetArrayLength());
        Assert.Empty(music.Requests); // no anonymous feed
        Assert.Equal(expired, res.Headers.Contains("X-Tube-Account"));
    }

    [Fact]
    public async Task Home_while_a_sign_in_is_pending_is_empty()
    {
        var (client, music) = Client(configured: true);
        await client.PostAsync("/api/account/login", Body("{}"));
        var home = await Json(await client.GetAsync("/api/home"));
        Assert.Equal(0, home.GetProperty("shelves").GetArrayLength());
        Assert.Empty(music.Requests);
    }

    [Fact]
    public async Task Home_signed_in_is_the_accounts_own_music()
    {
        dir.SignedIn();
        var (client, music) = Client(configured: true);
        var played = await client.PostAsync("/api/recent", Body("{\"kind\":\"track\",\"id\":\"IluRBvnYMoY\",\"title\":\"Give Life Back to Music\",\"subtitle\":\"Daft Punk\",\"image\":\"\"}"));
        Assert.Equal(HttpStatusCode.NoContent, played.StatusCode);
        var home = await Json(await client.GetAsync("/api/home"));
        var shelves = home.GetProperty("shelves");
        Assert.Equal(["Recently played", "Your playlists", "Saved albums", "Artists"], shelves.EnumerateArray().Select(s => s.GetProperty("title").GetString()));
        Assert.Equal("recent", shelves[0].GetProperty("kind").GetString());
        Assert.Equal("IluRBvnYMoY", shelves[0].GetProperty("items")[0].GetProperty("track").GetProperty("id").GetString());
        Assert.Equal("LM", shelves[1].GetProperty("items")[0].GetProperty("id").GetString());
        var album = shelves[2].GetProperty("items")[0];
        Assert.Equal(("playlist", "OLAK5uy_saved000000000000000000000000000", "Discovery"),
            (album.GetProperty("kind").GetString(), album.GetProperty("id").GetString(), album.GetProperty("title").GetString()));
        // Only the album page lookup (anonymous) reaches the music fake: no anonymous feed.
        Assert.All(music.Requests, r => Assert.Contains("VLOLAK5uy_saved", r.Body));
    }

    [Fact]
    public async Task Account_routes_report_state_and_start_the_device_flow()
    {
        var (client, _) = Client(configured: true);
        var info = await Json(await client.GetAsync("/api/info"));
        Assert.Equal("anonymous", info.GetProperty("account").GetString());
        Assert.True(info.GetProperty("accountLogin").GetBoolean());

        var account = await Json(await client.GetAsync("/api/account"));
        Assert.Equal("anonymous", account.GetProperty("state").GetString());
        Assert.True(account.GetProperty("loginAvailable").GetBoolean());

        var login = await client.PostAsync("/api/account/login", Body("{}"));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var pending = await Json(login);
        Assert.Equal("pending", pending.GetProperty("state").GetString());
        Assert.Equal("ABCD-EFGH", pending.GetProperty("userCode").GetString());
        Assert.Equal("https://www.google.com/device", pending.GetProperty("verificationUrl").GetString());
        Assert.True(pending.GetProperty("expiresAt").GetInt64() > 0);
        Assert.Equal("pending", (await Json(await client.GetAsync("/api/info"))).GetProperty("account").GetString());

        var logout = await Json(await client.PostAsync("/api/account/logout", Body("{}")));
        Assert.Equal("anonymous", logout.GetProperty("state").GetString());
        Assert.False(logout.TryGetProperty("userCode", out _));
    }

    [Fact]
    public async Task Login_is_503_when_not_configured_and_guarded_against_other_sites()
    {
        var (client, _) = Client(configured: false);
        var res = await client.PostAsync("/api/account/login", Body("{}"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Equal("Google sign-in is not configured (TUBE_GOOGLE_CLIENT_ID / TUBE_GOOGLE_CLIENT_SECRET)", (await Json(res)).GetProperty("error").GetString());
        Assert.False((await Json(await client.GetAsync("/api/info"))).GetProperty("accountLogin").GetBoolean());

        var form = await client.PostAsync("/api/account/login", new StringContent("x", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, form.StatusCode);
        var evil = new HttpRequestMessage(HttpMethod.Post, "/api/account/logout") { Content = Body("{}") };
        evil.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(evil)).StatusCode);
    }

    [Fact]
    public async Task Account_only_routes_are_401_when_not_signed_in()
    {
        var (client, _) = Client(configured: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/library")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/like/IluRBvnYMoY")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/like/IluRBvnYMoY", Body("{\"rating\":\"like\"}"))).StatusCode);
    }

    [Fact]
    public async Task Marks_route_answers_liked_and_in_playlist_ids()
    {
        dir.SignedIn();
        var (client, _) = Client(configured: true);
        var marks = await Json(await client.GetAsync("/api/marks?ids=IluRBvnYMoY,khnokW3Mw24,wU26xVT_vBU"));
        Assert.Equal(["IluRBvnYMoY"], marks.GetProperty("liked").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["khnokW3Mw24"], marks.GetProperty("inPlaylist").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/marks?ids=not-an-id")).StatusCode);
        var tooMany = string.Join(",", Enumerable.Range(0, 201).Select(i => "a" + i.ToString("D10")));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/marks?ids=" + tooMany)).StatusCode);
    }

    [Fact]
    public async Task Marks_and_artist_likes_are_empty_when_not_signed_in()
    {
        var (client, _) = Client(configured: true);
        var marks = await Json(await client.GetAsync("/api/marks?ids=IluRBvnYMoY"));
        Assert.Equal(0, marks.GetProperty("liked").GetArrayLength());
        var liked = await Json(await client.GetAsync("/api/artist/UCRr1xG_2WIDs18a6cIiCxeA/liked"));
        Assert.Equal(0, liked.GetProperty("tracks").GetArrayLength());
    }

    [Fact]
    public async Task Album_save_routes_validate_and_are_guarded()
    {
        dir.SignedIn();
        var (client, _) = Client(configured: true);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/album/VLnotanalbum/saved")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/album/MPREb_K8qWMWVqXGi/save", Body("{}"))).StatusCode);
        var evil = new HttpRequestMessage(HttpMethod.Post, "/api/album/MPREb_K8qWMWVqXGi/save") { Content = Body("{\"saved\":true}") };
        evil.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(evil)).StatusCode);
    }

    [Fact]
    public async Task Liked_playlist_opens_from_the_data_api_when_signed_in()
    {
        dir.SignedIn();
        var (client, music) = Client(configured: true);
        var page = await Json(await client.GetAsync("/api/playlist/LM"));
        Assert.Equal("VLLM", page.GetProperty("id").GetString());
        Assert.Equal("IluRBvnYMoY", page.GetProperty("tracks")[0].GetProperty("id").GetString());
        Assert.Empty(music.Requests);
    }
}
