using System.IO.Compression;
using System.Text.Json;

namespace Tunebox.Server.Tests;

// Fixtures are real WEB_REMIX responses captured on 2026-11-18 (gzipped). When YouTube changes a
// shape, capture a fresh response, drop it in Fixtures/ and these tests show what broke.
public class ParseTests
{
    static JsonElement Load(string name)
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".json.gz"));
        using var gz = new GZipStream(file, CompressionMode.Decompress);
        return JsonDocument.Parse(gz).RootElement.Clone();
    }

    [Fact]
    public void Search_songs_have_ids_artists_album_and_duration()
    {
        var songs = Parse.SearchItems(Load("s_songs")).Select(c => c.Track).OfType<Track>().ToList();
        Assert.True(songs.Count >= 10);
        var crush = songs.First(t => t.Id == "khnokW3Mw24");
        Assert.Equal("Instant Crush (feat. Julian Casablancas)", crush.Title);
        Assert.Equal(["Daft Punk", "Julian Casablancas"], crush.Artists.Select(a => a.Name));
        Assert.Equal("UCRr1xG_2WIDs18a6cIiCxeA", crush.Artists[0].Id);
        Assert.Equal("Random Access Memories", crush.Album?.Name);
        Assert.Equal("MPREb_K8qWMWVqXGi", crush.Album?.Id);
        Assert.Equal(5 * 60 + 38, crush.Duration);
        Assert.Contains("=w544-h544", crush.Thumb);
    }

    [Fact]
    public void Search_albums_artists_and_playlists_are_cards_of_the_right_kind()
    {
        var albums = Parse.SearchItems(Load("s_albums"));
        Assert.Contains(albums, c => c.Kind == "album" && c.Id == "MPREb_K8qWMWVqXGi" && c.Title == "Random Access Memories" && c.Subtitle.Contains("2013"));
        var artists = Parse.SearchItems(Load("s_artists"));
        Assert.Equal("artist", artists[0].Kind);
        Assert.Equal("Daft Punk", artists[0].Title);
        var playlists = Parse.SearchItems(Load("s_playlists"));
        Assert.All(playlists, c => Assert.Equal("playlist", c.Kind));
        Assert.All(playlists, c => Assert.StartsWith("VL", c.Id));
    }

    [Fact]
    public void Album_tracks_inherit_album_thumb_and_link()
    {
        var (album, cont) = Parse.Collection(Load("album"), "MPREb_K8qWMWVqXGi");
        Assert.Null(cont);
        Assert.Equal("album", album.Kind);
        Assert.Equal("Random Access Memories", album.Title);
        Assert.Equal("Daft Punk", album.Artists[0].Name);
        Assert.Equal(13, album.Tracks.Length);
        var first = album.Tracks[0];
        Assert.Equal("IluRBvnYMoY", first.Id);
        Assert.Equal("Give Life Back to Music", first.Title);
        Assert.Equal(4 * 60 + 36, first.Duration);
        Assert.Equal(album.Thumb, first.Thumb);
        Assert.Equal("MPREb_K8qWMWVqXGi", first.Album?.Id);
        Assert.All(album.Tracks, t => Assert.NotEmpty(t.Artists));
    }

    [Fact]
    public void Playlist_has_tracks_and_a_continuation_when_long()
    {
        var (pl, _) = Parse.Collection(Load("playlist"), "VLRDCLAK5uy_khQwAyXJRttZB8bRzMKqfS5eJRBQSkh78");
        Assert.Equal("playlist", pl.Kind);
        Assert.Equal("Going For Gold", pl.Title);
        Assert.True(pl.Tracks.Length >= 30);
        Assert.Equal("Spandau Ballet", pl.Tracks[0].Artists[0].Name);
        Assert.All(pl.Tracks, t => Assert.Equal(11, t.Id.Length));
    }

    [Fact]
    public void Long_playlist_continues_with_its_own_shelf_token()
    {
        var (pl, cont) = Parse.Collection(Load("playlist_long"), "VLRDCLAK5uy_l607eBFIYRZ_itkDW19eigUzFefu5bJ6Y");
        Assert.Equal(100, pl.Tracks.Length);
        Assert.NotNull(cont);
        var (more, _) = Parse.MoreTracks(Load("playlist_more"));
        Assert.True(more.Count >= 50);
        Assert.All(more, t => Assert.Equal(11, t.Id.Length));
    }

    [Fact]
    public void Artist_page_has_top_songs_radio_and_shelves()
    {
        var a = Parse.Artist(Load("artist"), "UCRr1xG_2WIDs18a6cIiCxeA");
        Assert.Equal("Daft Punk", a.Name);
        Assert.NotNull(a.Radio);
        Assert.StartsWith("RD", a.Radio!.PlaylistId);
        Assert.True(a.Songs.Length >= 5);
        Assert.Contains(a.Shelves, s => s.Title == "Albums" && s.Items.All(c => c.Kind == "album"));
        Assert.Contains(a.Shelves, s => s.Title == "Fans might also like" && s.Items[0].Kind == "artist");
    }

    [Fact]
    public void Radio_queue_parses_tracks_and_continuation()
    {
        var r = Parse.Radio(Load("next"));
        Assert.Equal(50, r.Tracks.Length);
        Assert.NotNull(r.Continuation);
        var hbfs = r.Tracks[1];
        Assert.Equal("Harder, Better, Faster, Stronger", hbfs.Title);
        Assert.Equal("Discovery", hbfs.Album?.Name);
        Assert.Equal(3 * 60 + 47, hbfs.Duration);
    }

    [Fact]
    public void Home_has_shelves_and_a_continuation()
    {
        var (shelves, cont) = Parse.Home(Load("home"));
        Assert.NotEmpty(shelves);
        Assert.All(shelves, s => Assert.NotEmpty(s.Title));
        Assert.NotNull(cont);
    }

    [Theory]
    [InlineData("4:36", 276)]
    [InlineData("1:02:03", 3723)]
    [InlineData("0:09", 9)]
    [InlineData("22M plays", 0)]
    [InlineData("2013", 0)]
    public void Seconds_reads_durations_only(string text, int expected) => Assert.Equal(expected, Parse.Seconds(text));

    [Theory]
    [InlineData("https://lh3.googleusercontent.com/abc=w60-h60-l90-rj", "https://lh3.googleusercontent.com/abc=w226-h226-l90-rj")]
    [InlineData("https://yt3.googleusercontent.com/x=w120-h120-p-l90-rj", "https://yt3.googleusercontent.com/x=w226-h226-l90-rj")]
    [InlineData("https://i.ytimg.com/vi/a/hqdefault.jpg", "https://i.ytimg.com/vi/a/hqdefault.jpg")]
    [InlineData("", "")]
    public void SizeThumb_rewrites_googleusercontent_only(string url, string expected) => Assert.Equal(expected, Parse.SizeThumb(url, 226));

    [Fact]
    public void Missing_fields_never_throw()
    {
        using var doc = JsonDocument.Parse("{}");
        Assert.Empty(Parse.SearchItems(doc.RootElement));
        Assert.Empty(Parse.Radio(doc.RootElement).Tracks);
        Assert.Empty(Parse.Home(doc.RootElement).shelves);
        Assert.Empty(Parse.Collection(doc.RootElement, "VLx").page.Tracks);
        Assert.Equal("", Parse.Artist(doc.RootElement, "UCx").Name);
    }
}
