using System.IO.Compression;
using System.Net;
using System.Text.Json;

namespace Tube.Server.Tests;

// The TV-client answers are hand-written in the shape ytmusicapi PR #1039 parses (tvBrowseRenderer >
// tvSecondaryNavRenderer tabs > gridRenderer of tileRenderers); not captured from a live account.
// The anonymous Music answers are the real fixtures (album = MPREb_K8qWMWVqXGi, album_playlist = its VLOLAK page).
public class AlbumLibraryTests : IDisposable
{
    const string Olak = "OLAK5uy_kNhM2yaBTOVwrcZJepB1C9P3-n5_Sfy5c";
    const string Album = "MPREb_K8qWMWVqXGi";

    readonly TempDir dir = new();
    readonly ManualClock clock = new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));

    public void Dispose() => dir.Dispose();

    static string Fixture(string name)
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".json.gz"));
        using var gz = new GZipStream(file, CompressionMode.Decompress);
        return new StreamReader(gz).ReadToEnd();
    }

    static string Tile(string playlistId, string title, string artist, string line2) =>
        "{\"tileRenderer\":{\"header\":{\"tileHeaderRenderer\":{\"thumbnail\":{\"thumbnails\":[{\"url\":\"https://lh3.googleusercontent.com/small=w60-h60\"},{\"url\":\"https://lh3.googleusercontent.com/big=w544-h544\"}]}}}," +
        "\"metadata\":{\"tileMetadataRenderer\":{\"title\":{\"runs\":[{\"text\":\"" + title + "\"}]},\"lines\":[" +
        "{\"lineRenderer\":{\"items\":[{\"lineItemRenderer\":{\"text\":{\"simpleText\":\"" + artist + "\"}}}]}}," +
        "{\"lineRenderer\":{\"items\":[{\"lineItemRenderer\":{\"text\":{\"simpleText\":\"" + line2 + "\"}}}]}}]}}," +
        "\"onSelectCommand\":{\"browseEndpoint\":{\"browseId\":\"VL" + playlistId + "\"}},\"contentType\":\"TILE_CONTENT_TYPE_PLAYLIST\"}}";

    static string LibraryPage(string? cont, params string[] tiles) =>
        "{\"contents\":{\"tvBrowseRenderer\":{\"content\":{\"tvSecondaryNavRenderer\":{\"sections\":[{\"tvSecondaryNavSectionRenderer\":{\"tabs\":[" +
        "{\"tabRenderer\":{\"title\":\"Playlists\",\"selected\":false}}," +
        "{\"tabRenderer\":{\"title\":\"Albums\",\"selected\":true,\"content\":{\"tvSurfaceContentRenderer\":{\"content\":{\"gridRenderer\":{\"items\":[" +
        string.Join(",", tiles) + "]" + (cont is null ? "" : ",\"continuations\":[{\"nextContinuationData\":{\"continuation\":\"" + cont + "\"}}]") +
        "}}}}}}]}}]}}}}}";

    static string Continuation(params string[] tiles) =>
        "{\"continuationContents\":{\"gridContinuation\":{\"items\":[" + string.Join(",", tiles) + "]}}}";

    const string TokenAnswer = "{\"access_token\":\"ya29.t\",\"expires_in\":3600,\"token_type\":\"Bearer\"}";

    (AlbumLibrary lib, FakeHttp google, FakeHttp music) Make(Func<FakeHttp.Req, (HttpStatusCode, string)> tv)
    {
        dir.SignedIn();
        var google = new FakeHttp(r => r.Uri.Host == "oauth2.googleapis.com" ? (HttpStatusCode.OK, TokenAnswer) : tv(r));
        var music = new FakeHttp(r =>
            r.Body.Contains("\"VL" + Olak + "\"") ? (HttpStatusCode.OK, Fixture("album_playlist"))
            : r.Body.Contains("\"" + Album + "\"") ? (HttpStatusCode.OK, Fixture("album"))
            : (HttpStatusCode.NotFound, "{}"));
        var opts = new Options(0, "en", "", "1.20251110.01.00", "web");
        var auth = new GoogleAuth("id", "secret", dir.Path, new HttpClient(google), clock, new StringWriter());
        return (new AlbumLibrary(new HttpClient(google), auth, new Music(new HttpClient(music), opts), opts, clock), google, music);
    }

    [Fact]
    public void Tv_library_page_parses_album_tiles_and_skips_others()
    {
        using var doc = JsonDocument.Parse(LibraryPage("NEXT", Tile(Olak, "Random Access Memories", "Daft Punk", "Album • 2013"),
            Tile("PLnotanalbum", "Mix", "me", "Playlist"), "{\"somethingElse\":{}}"));
        var (items, cont) = AlbumLibrary.LibraryPage(doc.RootElement);
        var a = Assert.Single(items);
        Assert.Equal((Olak, "Random Access Memories", "Daft Punk", "2013"), (a.PlaylistId, a.Title, a.Artist, a.Year));
        Assert.Equal("https://lh3.googleusercontent.com/big=w544-h544", a.Thumb);
        Assert.Equal("NEXT", cont);

        using var empty = JsonDocument.Parse("{}");
        Assert.Empty(AlbumLibrary.LibraryPage(empty.RootElement).items);
        Assert.Null(AlbumLibrary.Tile(empty.RootElement));
    }

    [Fact]
    public async Task Saved_albums_come_from_the_tv_client_and_open_their_album_page()
    {
        var (lib, google, _) = Make(r => r.Query("continuation") == "C2"
            ? (HttpStatusCode.OK, Continuation(Tile("OLAK5uy_other00000000000000000000000000000", "Other", "Someone", "Single • 2020")))
            : (HttpStatusCode.OK, LibraryPage("C2", Tile(Olak, "Random Access Memories", "Daft Punk", "Album • 2013"))));
        var cards = await lib.Albums();

        Assert.Equal(2, cards.Length);
        Assert.Equal(("album", Album, "Random Access Memories", "Daft Punk • 2013"), (cards[0].Kind, cards[0].Id, cards[0].Title, cards[0].Subtitle));
        // No album page found for the second one: it opens as the audio playlist.
        Assert.Equal(("playlist", "OLAK5uy_other00000000000000000000000000000"), (cards[1].Kind, cards[1].Id));

        var calls = google.To("music.youtube.com/youtubei/v1/browse");
        Assert.Equal(2, calls.Count);
        using var body = JsonDocument.Parse(calls[0].Body);
        var client = body.RootElement.GetProperty("context").GetProperty("client");
        Assert.Equal("TVHTML5", client.GetProperty("clientName").GetString());
        Assert.Equal(Options.DefaultTvClientVersion, client.GetProperty("clientVersion").GetString());
        Assert.Equal("FEmusic_liked_albums", body.RootElement.GetProperty("browseId").GetString());
        Assert.All(calls, c => Assert.Equal("ya29.t", c.Bearer));
        Assert.All(calls, c => Assert.Contains("Cobalt", c.Headers["User-Agent"]));
        Assert.Equal("C2", calls[1].Query("ctoken"));
    }

    [Fact]
    public async Task Save_likes_the_audio_playlist_and_shows_at_once()
    {
        var saved = false;
        var (lib, google, _) = Make(r =>
        {
            if (r.Path.EndsWith("/like/like")) { saved = true; return (HttpStatusCode.OK, "{}"); }
            if (r.Path.EndsWith("/like/removelike")) return (HttpStatusCode.OK, "{}");
            // Google's list lags: the album is not in it yet right after saving.
            return (HttpStatusCode.OK, LibraryPage(null));
        });
        Assert.False(await lib.IsSaved(Album));
        await lib.Save(Album, true);
        Assert.True(saved);
        var like = google.To("/like/like").Single();
        using (var body = JsonDocument.Parse(like.Body))
        {
            Assert.Equal(Olak, body.RootElement.GetProperty("target").GetProperty("playlistId").GetString());
            Assert.Equal("TVHTML5", body.RootElement.GetProperty("context").GetProperty("client").GetProperty("clientName").GetString());
        }
        Assert.True(await lib.IsSaved(Album));

        await lib.Save(Album, false);
        Assert.Single(google.To("/like/removelike"));
        Assert.False(await lib.IsSaved(Album));

        // After a while only Google's list counts again.
        await lib.Save(Album, true);
        clock.Now += TimeSpan.FromMinutes(10);
        Assert.False(await lib.IsSaved(Album));
    }

    [Fact]
    public async Task A_refused_tv_client_is_an_upstream_error()
    {
        var (lib, _, _) = Make(_ => (HttpStatusCode.BadRequest, "{\"error\":{\"code\":400,\"message\":\"Request contains an invalid argument.\"}}"));
        var e = await Assert.ThrowsAsync<UpstreamException>(() => lib.Albums());
        Assert.Contains("400", e.Message);
        Assert.Empty(await YouTubeData.Section(lib.Albums()));
    }

    [Fact]
    public async Task A_second_401_is_an_upstream_error_and_does_not_expire_the_sign_in()
    {
        var (lib, google, _) = Make(_ => (HttpStatusCode.Unauthorized, "{}"));
        await Assert.ThrowsAsync<UpstreamException>(() => lib.Albums());
        Assert.Equal(2, google.To("/youtubei/v1/browse").Count);
        Assert.Equal(2, google.To("oauth2.googleapis.com").Count); // first token, then one forced refresh
    }
}
