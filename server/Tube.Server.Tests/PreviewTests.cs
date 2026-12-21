using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Transit;

namespace Tube.Server.Tests;

public class RecentStoreTests : IDisposable
{
    readonly TempDir dir = new();
    public void Dispose() => dir.Dispose();

    static RecentEntry E(string kind, string id) => new(kind, id, "T " + id, "sub", "", 0);

    [Fact]
    public void Newest_first_one_per_kind_and_id()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
        var s = new RecentStore(dir.Path, clock);
        s.Add("", E("album", "MPREb_1"));
        clock.Now = clock.Now.AddMinutes(1);
        s.Add("", E("playlist", "PLone"));
        clock.Now = clock.Now.AddMinutes(1);
        s.Add("", E("album", "MPREb_1")); // again: moves to the front
        var list = s.List("");
        Assert.Equal(["MPREb_1", "PLone"], list.Select(e => e.Id));
        Assert.Equal(clock.Now.ToUnixTimeSeconds(), list[0].At);
    }

    [Fact]
    public void Capped_at_30_and_kept_across_restarts()
    {
        var s = new RecentStore(dir.Path);
        for (var i = 0; i < 40; i++) s.Add("", E("playlist", "PL" + i.ToString("D3")));
        var list = new RecentStore(dir.Path).List(""); // a fresh store reads recent.json
        Assert.Equal(RecentStore.Cap, list.Length);
        Assert.Equal("PL039", list[0].Id);
        Assert.Equal("PL010", list[^1].Id);
    }

    [Fact]
    public void Buckets_are_separate_and_null_merges_them()
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch.AddDays(100));
        var s = new RecentStore(dir.Path, clock);
        s.Add("", E("album", "MPREb_a"));
        clock.Now = clock.Now.AddSeconds(5);
        s.Add("kai", E("album", "MPREb_b"));
        Assert.Equal(["MPREb_a"], s.List("").Select(e => e.Id));
        Assert.Equal(["MPREb_b"], s.List("kai").Select(e => e.Id));
        Assert.Equal(["MPREb_b", "MPREb_a"], s.List(null).Select(e => e.Id));
        Assert.Empty(s.List("nobody"));
        Assert.Equal("", RecentStore.Bucket("device"));
        Assert.Equal("kai", RecentStore.Bucket("kai"));
    }

    [Fact]
    public void A_broken_file_starts_empty()
    {
        File.WriteAllText(Path.Combine(dir.Path, "recent.json"), "{ nope");
        var s = new RecentStore(dir.Path);
        Assert.Empty(s.List(""));
        s.Add("", E("track", "IluRBvnYMoY"));
        Assert.Single(s.List(""));
    }

    [Theory]
    [InlineData("track", "IluRBvnYMoY", true)]
    [InlineData("track", "short", false)]
    [InlineData("album", "MPREb_abc", true)]
    [InlineData("playlist", "VLPLabc", true)]
    [InlineData("radio", "PLabc", false)]
    [InlineData("album", "bad id!", false)]
    public void Clean_validates_kind_and_id(string kind, string id, bool ok) =>
        Assert.Equal(ok, RecentStore.Clean(new RecentBody(kind, id, "Title", null, null), 0) is not null);

    [Fact]
    public void Clean_trims_strips_vl_and_drops_foreign_images()
    {
        var e = RecentStore.Clean(new RecentBody("playlist", "VLPLabc", "  " + new string('x', 300) + "  ", null, "https://evil.example/a.jpg"), 0)!;
        Assert.Equal("PLabc", e.Id);
        Assert.Equal(200, e.Title.Length);
        Assert.Equal("", e.Image);
        Assert.Equal("", e.Subtitle);
        var ok = RecentStore.Clean(new RecentBody("album", "MPREb_1", "A", "B", "https://lh3.googleusercontent.com/x=w544-h544-l90-rj"), 0)!;
        Assert.StartsWith("https://lh3.googleusercontent.com/", ok.Image);
        Assert.Null(RecentStore.Clean(new RecentBody("album", "MPREb_1", "   ", null, null), 0));
    }
}

public class PreviewLogicTests
{
    [Fact]
    public void Sized_asks_google_for_300_square_and_ytimg_for_hqdefault()
    {
        Assert.Equal("https://lh3.googleusercontent.com/abc=w300-h300-l90-rj", Preview.Sized("https://lh3.googleusercontent.com/abc=w544-h544-l90-rj"));
        Assert.Equal("https://yt3.ggpht.com/abc=s300-c", Preview.Sized("https://yt3.ggpht.com/abc=s544-c-k-c0x00ffffff-no-rj"));
        Assert.Equal("https://i.ytimg.com/vi/x/hqdefault.jpg", Preview.Sized("https://i.ytimg.com/vi/x/mqdefault.jpg"));
    }

    [Fact]
    public void Collections_come_before_single_tracks_keeping_newest_first()
    {
        RecentEntry E(string kind, string id) => new(kind, id, id, "", "", 0);
        var order = Preview.Order([E("track", "t1"), E("album", "a1"), E("track", "t2"), E("playlist", "p1")]);
        Assert.Equal(["a1", "p1", "t1", "t2"], order.Select(e => e.Id));
    }
}

/// <summary>/api/recent and /tv/preview.json in the real host; Google and YouTube answered by fakes (no network).</summary>
public sealed class PreviewApiTests : IDisposable
{
    const string DeviceKey = "test-device-key";
    readonly TubeApp app = new();
    readonly TempDir dir = new();

    public void Dispose()
    {
        app.Dispose();
        dir.Dispose();
    }

    static (HttpStatusCode, string) Google(FakeHttp.Req r) => r.Uri.Host == "oauth2.googleapis.com"
        ? (HttpStatusCode.OK, "{\"access_token\":\"ya29.t\",\"expires_in\":3600}")
        : r.Path switch
        {
            "/youtube/v3/playlists" => (HttpStatusCode.OK,
                "{\"items\":[{\"id\":\"PLroadtrip\",\"snippet\":{\"title\":\"Road trip\",\"thumbnails\":{\"high\":{\"url\":\"https://i.ytimg.com/vi/abc/hqdefault.jpg\"}}},\"contentDetails\":{\"itemCount\":3}}," +
                "{\"id\":\"PLnoart\",\"snippet\":{\"title\":\"No art\"},\"contentDetails\":{\"itemCount\":1}}]}"),
            "/youtube/v3/videos" => (HttpStatusCode.OK, "{\"items\":[]}"),
            _ => (HttpStatusCode.OK, "{\"items\":[]}"),
        };

    HttpClient Client(bool signedIn, TransitAuthOptions? gate = null)
    {
        if (signedIn) dir.SignedIn();
        var google = new HttpClient(new FakeHttp(Google));
        var auth = new GoogleAuth("id", "secret", dir.Path, google, null, new StringWriter(), (_, ct) => Task.Delay(Timeout.Infinite, ct));
        return app.WithWebHostBuilder(b =>
        {
            b.UseSetting("TUBE_DATA", dir.Path);
            b.ConfigureServices(s =>
            {
                s.RemoveAll<GoogleAuth>();
                s.RemoveAll<YouTubeData>();
                s.AddSingleton(auth);
                s.AddSingleton(new YouTubeData(google, auth));
                if (gate is not null)
                {
                    s.RemoveAll<TransitAuth>();
                    s.RemoveAll<TransitAuthOptions>();
                    s.AddSingleton(gate);
                    s.AddSingleton(new TransitAuth(gate));
                }
            });
        }).CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    static Task<HttpResponseMessage> Post(HttpClient c, string kind, string id, string title, string? image = "https://lh3.googleusercontent.com/a=w544-h544-l90-rj", string sub = "Daft Punk") =>
        c.PostAsync("/api/recent", Body(JsonSerializer.Serialize(new { kind, id, title, subtitle = sub, image })));

    static async Task<JsonElement> Preview(HttpClient c, string path = "/tv/preview.json")
    {
        var res = await c.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("application/json", res.Content.Headers.ContentType?.MediaType);
        return JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;
    }

    [Fact]
    public async Task Nothing_played_and_not_signed_in_is_ok_with_no_sections()
    {
        var p = await Preview(Client(signedIn: false));
        Assert.Equal(0, p.GetProperty("sections").GetArrayLength());
        Assert.True(p.GetProperty("expires").GetInt64() > DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task Recent_plays_become_tiles_collections_first_with_play_actions()
    {
        var c = Client(signedIn: false);
        Assert.Equal(HttpStatusCode.NoContent, (await Post(c, "track", "IluRBvnYMoY", "Give Life Back to Music")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Post(c, "album", "MPREb_abc", "Discovery")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Post(c, "playlist", "VLPLmix", "Mix", "https://i.ytimg.com/vi/x/hqdefault.jpg")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Post(c, "album", "MPREb_abc", "Discovery")).StatusCode); // dedupe
        var p = await Preview(c);
        var sections = p.GetProperty("sections");
        Assert.Equal(1, sections.GetArrayLength());
        Assert.Equal("Jump back in", sections[0].GetProperty("title").GetString());
        var tiles = sections[0].GetProperty("tiles");
        Assert.Equal(["Discovery", "Mix", "Give Life Back to Music"], tiles.EnumerateArray().Select(t => t.GetProperty("title").GetString()));
        var first = tiles[0];
        Assert.True(first.GetProperty("is_playable").GetBoolean());
        Assert.Equal("1by1", first.GetProperty("image_ratio").GetString());
        Assert.Equal("4by3", tiles[1].GetProperty("image_ratio").GetString()); // ytimg thumbnail
        Assert.Equal("Daft Punk", first.GetProperty("subtitle").GetString());
        using var action = JsonDocument.Parse(first.GetProperty("action_data").GetString()!);
        Assert.Equal("play", action.RootElement.GetProperty("a").GetString());
        Assert.Equal("MPREb_abc", action.RootElement.GetProperty("id").GetString());
        Assert.Equal("album", action.RootElement.GetProperty("kind").GetString());
        using var playlist = JsonDocument.Parse(tiles[1].GetProperty("action_data").GetString()!);
        Assert.Equal("PLmix", playlist.RootElement.GetProperty("id").GetString()); // VL prefix dropped
        var img = first.GetProperty("image_url").GetString()!;
        Assert.StartsWith("http://localhost/tv/preview/img?u=", img);
        Assert.Contains(Uri.EscapeDataString("https://lh3.googleusercontent.com/a=w300-h300-l90-rj"), img);
    }

    [Fact]
    public async Task Bad_recent_posts_are_refused()
    {
        var c = Client(signedIn: false);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(c, "radio", "PLx", "x")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(c, "track", "nope", "x")).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await c.PostAsync("/api/recent", new StringContent("{}", Encoding.UTF8, "text/plain"))).StatusCode);
        var evil = new HttpRequestMessage(HttpMethod.Post, "/api/recent") { Content = Body("{\"kind\":\"album\",\"id\":\"MPREb_1\",\"title\":\"x\"}") };
        evil.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(evil)).StatusCode);
        Assert.Equal(0, (await Preview(c)).GetProperty("sections").GetArrayLength());
    }

    [Fact]
    public async Task Signed_in_adds_account_playlists_skipping_those_without_art_and_duplicates()
    {
        var c = Client(signedIn: true);
        await Post(c, "playlist", "PLroadtrip", "Road trip", "https://i.ytimg.com/vi/abc/hqdefault.jpg");
        var sections = (await Preview(c)).GetProperty("sections");
        // Road trip is already in "Jump back in" (same action), "No art" has no image: nothing is left for the second section.
        Assert.Equal(["Jump back in"], sections.EnumerateArray().Select(s => s.GetProperty("title").GetString()));

    }

    [Fact]
    public async Task Signed_in_without_recent_plays_lists_the_playlists()
    {
        var c = Client(signedIn: true);
        var sections = (await Preview(c)).GetProperty("sections");
        Assert.Equal(1, sections.GetArrayLength());
        Assert.Equal("Your playlists", sections[0].GetProperty("title").GetString());
        var tiles = sections[0].GetProperty("tiles");
        Assert.Equal(1, tiles.GetArrayLength());
        Assert.Equal("Road trip", tiles[0].GetProperty("title").GetString());
        Assert.Equal("4by3", tiles[0].GetProperty("image_ratio").GetString());
    }

    [Fact]
    public async Task At_most_20_tiles_in_all()
    {
        var c = Client(signedIn: false);
        for (var i = 0; i < 25; i++) await Post(c, "playlist", "PL" + i.ToString("D3"), "P" + i);
        var tiles = (await Preview(c)).GetProperty("sections")[0].GetProperty("tiles");
        Assert.Equal(Tube.Server.Preview.MaxRecent, tiles.GetArrayLength());
        Assert.Equal("P24", tiles[0].GetProperty("title").GetString());
    }

    [Fact]
    public async Task Preview_image_endpoint_validates_the_host()
    {
        var c = Client(signedIn: false);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/tv/preview/img?u=https://evil.example/a.jpg")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/tv/preview/img")).StatusCode);
    }

    [Fact]
    public async Task Gate_on_the_preview_needs_the_device_key_in_the_url_and_images_carry_it()
    {
        var users = Path.Combine(dir.Path, "users.json");
        var u = new TransitUser { Name = "kai", Version = 1 };
        TransitAuth.SetPin(u, "1234", 1000);
        File.WriteAllText(users, JsonSerializer.Serialize(new { users = new[] { new { name = u.Name, pinHash = u.PinHash, salt = u.Salt, iterations = u.Iterations, version = u.Version } } }));
        var c = Client(signedIn: false, new TransitAuthOptions { AppName = "Tube", Secret = "s", DeviceKey = DeviceKey, UsersPath = users });
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/tv/preview.json")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/tv/preview.json?k=wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/tv/preview/img?u=x")).StatusCode);

        var post = new HttpRequestMessage(HttpMethod.Post, "/api/recent") { Content = Body("{\"kind\":\"album\",\"id\":\"MPREb_1\",\"title\":\"Disc\",\"image\":\"https://lh3.googleusercontent.com/a=w544-h544-l90-rj\"}") };
        post.Headers.Add("X-Transit-Device", DeviceKey);
        Assert.Equal(HttpStatusCode.NoContent, (await c.SendAsync(post)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync("/api/recent?k=" + DeviceKey, Body("{}"))).StatusCode); // k is for the preview paths only

        var p = await Preview(c, "/tv/preview.json?k=" + DeviceKey);
        var img = p.GetProperty("sections")[0].GetProperty("tiles")[0].GetProperty("image_url").GetString()!;
        Assert.EndsWith("&k=" + DeviceKey, img);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/tv/preview/img?u=bad&k=" + DeviceKey)).StatusCode); // past the gate
    }
}
