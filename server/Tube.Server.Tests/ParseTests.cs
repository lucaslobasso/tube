using System.IO.Compression;
using System.Text.Json;

namespace Tube.Server.Tests;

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
    public void Album_audio_playlist_page_links_tracks_to_the_album()
    {
        // album_playlist: the anonymous browse of VLOLAK... (captured 2026-12-21), how saved albums find their album page.
        var (page, _) = Parse.Collection(Load("album_playlist"), "VLOLAK5uy_kNhM2yaBTOVwrcZJepB1C9P3-n5_Sfy5c");
        Assert.Equal("playlist", page.Kind);
        Assert.Null(page.AudioPlaylistId);
        Assert.NotEmpty(page.Tracks);
        Assert.Equal("MPREb_K8qWMWVqXGi", page.Tracks[0].Album?.Id);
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
        // What "Save to library" saves: the album's audio playlist, from the header's Play button.
        Assert.Equal("OLAK5uy_kNhM2yaBTOVwrcZJepB1C9P3-n5_Sfy5c", album.AudioPlaylistId);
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
        Assert.Null(Parse.ArtistAlbumsLink(doc.RootElement));
        Assert.Empty(Parse.Grid(doc.RootElement).cards);
    }

    [Fact]
    public void Artist_albums_link_is_the_first_discography_more_button()
    {
        var link = Parse.ArtistAlbumsLink(Load("artist"));
        Assert.NotNull(link);
        Assert.Equal("Albums", link!.Value.Title);
        Assert.Equal("MPADUCRr1xG_2WIDs18a6cIiCxeA", link.Value.BrowseId);
        Assert.Equal("ggMIegYIARoCAQI%3D", link.Value.Params); // not the "Singles & EPs" one (...IAhoCAQI)
    }

    // artist_albums: a real discography (albums) browse response captured anonymously on 2026-11-28,
    // trimmed to 4 tiles; the 4th tile's type was changed to "EP" by hand to test the filter.
    [Fact]
    public void Discography_grid_parses_albums_and_drops_eps_and_singles()
    {
        var (cards, cont) = Parse.Grid(Load("artist_albums"));
        Assert.Null(cont);
        Assert.Equal(4, cards.Count);
        Assert.All(cards, c => Assert.Equal("album", c.Kind));
        Assert.Equal("MPREb_K8qWMWVqXGi", cards[1].Id);
        Assert.Equal("Random Access Memories", cards[1].Title);
        Assert.Equal("Album • 2013", cards[1].Subtitle);
        Assert.Contains("=w544-h544", cards[1].Thumb);
        var albums = cards.Where(Parse.IsFullAlbum).Select(c => c.Title).ToList();
        Assert.Equal(["Random Access Memories (Drumless Edition)", "Random Access Memories", "TRON: Legacy"], albums);
        Assert.False(Parse.IsFullAlbum(cards[1] with { Subtitle = "Single • 2023" }));
    }

    [Fact]
    public void Grid_continuations_are_read_in_both_shapes()
    {
        const string Tile = "{\"musicTwoRowItemRenderer\":{\"title\":{\"runs\":[{\"text\":\"Homework\"}]},\"subtitle\":{\"runs\":[{\"text\":\"Album\"},{\"text\":\" • \"},{\"text\":\"1997\"}]}," +
            "\"navigationEndpoint\":{\"browseEndpoint\":{\"browseId\":\"MPREb_homework\",\"browseEndpointContextSupportedConfigs\":{\"browseEndpointContextMusicConfig\":{\"pageType\":\"MUSIC_PAGE_TYPE_ALBUM\"}}}}}}";
        var old = JsonDocument.Parse("{\"continuationContents\":{\"gridContinuation\":{\"items\":[" + Tile + "],\"continuations\":[{\"nextContinuationData\":{\"continuation\":\"C2\"}}]}}}").RootElement;
        var (a, c1) = Parse.Grid(old);
        Assert.Equal("MPREb_homework", a.Single().Id);
        Assert.Equal("C2", c1);
        var fresh = JsonDocument.Parse("{\"onResponseReceivedActions\":[{\"appendContinuationItemsAction\":{\"continuationItems\":[" + Tile +
            ",{\"continuationItemRenderer\":{\"continuationEndpoint\":{\"continuationCommand\":{\"token\":\"C3\"}}}}]}}]}").RootElement;
        var (b, c2) = Parse.Grid(fresh);
        Assert.Single(b);
        Assert.Equal("C3", c2);
    }

    [Fact]
    public void Track_info_has_album_artist_and_the_lyrics_id()
    {
        var (info, lyricsId) = Parse.TrackInfoOf(Load("next_lyrics"), "khnokW3Mw24");
        Assert.True(info.Lyrics);
        Assert.StartsWith("MPLY", lyricsId);
        Assert.Equal("Random Access Memories", info.Album?.Name);
        Assert.StartsWith("MPREb", info.Album?.Id);
        Assert.Equal("Daft Punk", info.Artist?.Name);
        Assert.StartsWith("UC", info.Artist?.Id);
    }

    [Fact]
    public void Track_info_without_a_lyrics_tab_says_so()
    {
        using var doc = JsonDocument.Parse("""
            {"contents":{"singleColumnMusicWatchNextResultsRenderer":{"tabbedRenderer":{"watchNextTabbedResultsRenderer":{"tabs":[
              {"tabRenderer":{"title":"Up next","content":{"musicQueueRenderer":{"content":{"playlistPanelRenderer":{"contents":[
                {"playlistPanelVideoRenderer":{"videoId":"aaaaaaaaaaa","title":{"runs":[{"text":"T"}]},
                 "longBylineText":{"runs":[{"text":"Someone"}]}}}]}}}}}},
              {"tabRenderer":{"title":"Lyrics","unselectable":true}}]}}}}}
            """);
        var (info, lyricsId) = Parse.TrackInfoOf(doc.RootElement, "aaaaaaaaaaa");
        Assert.False(info.Lyrics);
        Assert.Null(lyricsId);
        Assert.Null(info.Album);
        Assert.Equal("Someone", info.Artist?.Name);
    }

    [Fact]
    public void Lyrics_page_has_text_and_source()
    {
        var l = Parse.LyricsOf(Load("lyrics"));
        Assert.NotNull(l);
        Assert.True(l!.Text.Length > 50);
        Assert.Contains((char)10, l.Text);
        Assert.StartsWith("Source:", l.Source);
    }

    [Fact]
    public void Lyrics_and_track_info_never_throw_on_odd_input()
    {
        using var doc = JsonDocument.Parse("{}");
        Assert.Null(Parse.LyricsOf(doc.RootElement));
        var (info, id) = Parse.TrackInfoOf(doc.RootElement, "aaaaaaaaaaa");
        Assert.False(info.Lyrics);
        Assert.Null(id);
        Assert.Empty(Parse.ArtistDiscographyLinks(doc.RootElement));
        Assert.Equal("", Parse.ArtistSongsPlaylist(doc.RootElement));
        using var odd = JsonDocument.Parse("""{"contents":{"sectionListRenderer":{"contents":[{"musicDescriptionShelfRenderer":{"description":{"runs":[]}}}]}}}""");
        Assert.Null(Parse.LyricsOf(odd.RootElement));
    }

    [Fact]
    public void Artist_page_links_both_discography_carousels_the_songs_playlist_and_tags_similar()
    {
        var root = Load("artist");
        var links = Parse.ArtistDiscographyLinks(root);
        Assert.Equal(["Albums", "Singles & EPs"], links.Select(l => l.Title));
        Assert.Equal("ggMIegYIAhoCAQI%3D", links[1].Params);
        Assert.StartsWith("VL", Parse.ArtistSongsPlaylist(root));
        var a = Parse.Artist(root, "UCRr1xG_2WIDs18a6cIiCxeA");
        var similar = Assert.Single(a.Shelves, s => s.Kind == "similar");
        Assert.Equal("Fans might also like", similar.Title);
        Assert.All(a.Shelves.Where(s => s.Kind is null), s => Assert.NotEqual("artist", s.Items[0].Kind));
    }

    [Fact]
    public void Singles_discography_page_parses_into_non_album_tiles()
    {
        var (cards, _) = Parse.Grid(Load("artist_singles"));
        Assert.NotEmpty(cards);
        var singles = cards.Where(c => c.Kind == "album" && !Parse.IsFullAlbum(c)).ToList();
        Assert.NotEmpty(singles);
        Assert.All(singles, c => Assert.StartsWith("MPREb", c.Id));
    }
}
