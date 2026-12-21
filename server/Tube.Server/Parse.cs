using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tube.Server;

/// <summary>
/// Turns YouTube Music's private API responses (WEB_REMIX client) into the neutral models.
/// Every lookup tolerates missing fields: YouTube changes shapes without notice, and one odd
/// item must never break a whole page.
/// </summary>
public static partial class Parse
{
    // ---- JSON helpers -------------------------------------------------------------------

    /// <summary>Walks a path of property names and array indexes. Returns default when any step is missing.</summary>
    internal static JsonElement At(this JsonElement e, params object[] path)
    {
        foreach (var step in path)
        {
            if (step is string name)
            {
                if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out e)) return default;
            }
            else if (step is int i)
            {
                if (e.ValueKind != JsonValueKind.Array) return default;
                if (i < 0) i += e.GetArrayLength();
                if (i < 0 || i >= e.GetArrayLength()) return default;
                e = e[i];
            }
        }
        return e;
    }

    internal static string Str(this JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";

    internal static IEnumerable<JsonElement> Items(this JsonElement e) =>
        e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];

    /// <summary>The text of a { runs: [...] } or { simpleText } object.</summary>
    internal static string Text(JsonElement t)
    {
        var simple = t.At("simpleText");
        if (simple.ValueKind == JsonValueKind.String) return simple.Str();
        var parts = new List<string>();
        foreach (var r in t.At("runs").Items()) parts.Add(r.At("text").Str());
        return string.Concat(parts);
    }

    static string BrowseId(JsonElement run) => run.At("navigationEndpoint", "browseEndpoint", "browseId").Str();

    static string PageType(JsonElement endpoint) =>
        endpoint.At("browseEndpointContextSupportedConfigs", "browseEndpointContextMusicConfig", "pageType").Str();

    /// <summary>The largest thumbnail in a thumbnails array, resized to a square that suits both TV and desktop.</summary>
    internal static string Thumb(JsonElement thumbs)
    {
        var url = thumbs.At(-1, "url").Str();
        return SizeThumb(url, 544);
    }

    /// <summary>googleusercontent URLs end in "=w60-h60-..." and can be asked for any size.</summary>
    public static string SizeThumb(string url, int px)
    {
        if (url.Length == 0) return url;
        if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;
        if (!url.Contains("googleusercontent.com", StringComparison.Ordinal) && !url.Contains("ggpht.com", StringComparison.Ordinal)) return url;
        var m = SizeSuffix().Match(url);
        return m.Success ? url[..m.Index] + $"=w{px}-h{px}-l90-rj" : url;
    }

    [GeneratedRegex(@"=w\d+-h\d+[^/]*$")]
    private static partial Regex SizeSuffix();

    [GeneratedRegex(@"^\d{1,3}(:\d{2}){1,2}$")]
    private static partial Regex DurationText();

    /// <summary>"4:36" or "1:02:03" to seconds; 0 when it is not a duration.</summary>
    public static int Seconds(string text)
    {
        text = text.Trim();
        if (!DurationText().IsMatch(text)) return 0;
        var total = 0;
        foreach (var p in text.Split(':')) total = total * 60 + int.Parse(p);
        return total;
    }

    static bool IsArtistId(string id) => id.StartsWith("UC", StringComparison.Ordinal) || id.StartsWith("FEmusic_library_privately_owned_artist", StringComparison.Ordinal);
    static bool IsAlbumId(string id) => id.StartsWith("MPREb", StringComparison.Ordinal);

    static readonly HashSet<string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Song", "Video", "Album", "Single", "EP", "Playlist", "Artist", "Episode", "Podcast", "Profile",
    };

    /// <summary>Artists and album from the runs of a byline such as "Daft Punk • Discovery • 2001".</summary>
    static (List<Ref> artists, Ref? album, int duration) Byline(IEnumerable<JsonElement> runs)
    {
        var artists = new List<Ref>();
        Ref? album = null;
        var duration = 0;
        var plain = new List<string>();
        foreach (var r in runs)
        {
            var text = r.At("text").Str();
            var id = BrowseId(r);
            if (id.Length > 0 && IsArtistId(id)) artists.Add(new Ref(id, text));
            else if (id.Length > 0 && IsAlbumId(id)) album ??= new Ref(id, text);
            else if (Seconds(text) > 0) duration = Seconds(text);
            else if (id.Length == 0) plain.Add(text);
        }
        if (artists.Count == 0)
        {
            // Some artists (e.g. on video uploads) are plain text. Take the first part of the byline that is not a label.
            foreach (var segment in string.Concat(plain).Split('•'))
            {
                var name = segment.Trim();
                if (name.Length == 0 || Labels.Contains(name) || name.Any(char.IsDigit) && (name.Contains("views") || name.Contains("plays"))) continue;
                artists.Add(new Ref("", name));
                break;
            }
        }
        return (artists, album, duration);
    }

    // ---- Items ------------------------------------------------------------------------------

    /// <summary>One row of a list (search results, album and playlist tracks, artist top songs).</summary>
    public static Card? ListItem(JsonElement r)
    {
        var cols = r.At("flexColumns").Items().Select(c => c.At("musicResponsiveListItemFlexColumnRenderer", "text")).ToList();
        if (cols.Count == 0) return null;
        var title = Text(cols[0]);
        var thumb = Thumb(r.At("thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"));
        var browse = r.At("navigationEndpoint", "browseEndpoint");

        var videoId = r.At("playlistItemData", "videoId").Str();
        if (videoId.Length == 0) videoId = cols[0].At("runs", 0, "navigationEndpoint", "watchEndpoint", "videoId").Str();
        if (videoId.Length == 0)
            videoId = r.At("overlay", "musicItemThumbnailOverlayRenderer", "content", "musicPlayButtonRenderer", "playNavigationEndpoint", "watchEndpoint", "videoId").Str();

        if (browse.ValueKind == JsonValueKind.Undefined && videoId.Length > 0)
        {
            var runs = cols.Skip(1).SelectMany(c => c.At("runs").Items());
            var (artists, album, duration) = Byline(runs);
            foreach (var f in r.At("fixedColumns").Items())
            {
                var d = Seconds(Text(f.At("musicResponsiveListItemFixedColumnRenderer", "text")));
                if (d > 0) duration = d;
            }
            var track = new Track(videoId, title, artists.ToArray(), album, duration, thumb);
            return new Card("song", videoId, title, Subtitle(track), thumb, track);
        }

        var browseId = LibraryArtist(browse.At("browseId").Str());
        if (browseId.Length == 0) return null;
        var kind = KindOf(PageType(browse), browseId);
        if (kind is null) return null;
        var subtitle = string.Join(" • ", cols.Skip(1).Select(Text).Where(s => s.Length > 0));
        return new Card(kind, browseId, title, subtitle, thumb, null);
    }

    /// <summary>A tile in a carousel (home, artist albums, related artists).</summary>
    public static Card? TwoRowItem(JsonElement t)
    {
        var title = Text(t.At("title"));
        var subtitleEl = t.At("subtitle");
        var subtitle = Text(subtitleEl);
        var thumb = Thumb(t.At("thumbnailRenderer", "musicThumbnailRenderer", "thumbnail", "thumbnails"));
        var nav = t.At("navigationEndpoint");

        var videoId = nav.At("watchEndpoint", "videoId").Str();
        if (videoId.Length > 0)
        {
            var (artists, album, duration) = Byline(subtitleEl.At("runs").Items());
            var track = new Track(videoId, title, artists.ToArray(), album, duration, thumb);
            var video = nav.At("watchEndpoint", "watchEndpointMusicSupportedConfigs", "watchEndpointMusicConfig", "musicVideoType").Str();
            return new Card(video == "MUSIC_VIDEO_TYPE_ATV" ? "song" : "video", videoId, title, subtitle, thumb, track);
        }

        var browse = nav.At("browseEndpoint");
        var browseId = LibraryArtist(browse.At("browseId").Str());
        if (browseId.Length == 0) return null;
        var kind = KindOf(PageType(browse), browseId);
        return kind is null ? null : new Card(kind, browseId, title, subtitle, thumb, null);
    }

    /// <summary>A row of the radio / up-next queue.</summary>
    public static Track? PanelVideo(JsonElement v)
    {
        var wrapped = v.At("playlistPanelVideoWrapperRenderer", "primaryRenderer", "playlistPanelVideoRenderer");
        if (wrapped.ValueKind == JsonValueKind.Object) v = wrapped;
        else v = v.At("playlistPanelVideoRenderer");
        var id = v.At("videoId").Str();
        if (id.Length == 0) return null;
        var (artists, album, _) = Byline(v.At("longBylineText", "runs").Items());
        return new Track(id, Text(v.At("title")), artists.ToArray(), album, Seconds(Text(v.At("lengthText"))),
            Thumb(v.At("thumbnail", "thumbnails")));
    }

    static string? KindOf(string pageType, string browseId) => pageType switch
    {
        "MUSIC_PAGE_TYPE_ALBUM" or "MUSIC_PAGE_TYPE_AUDIOBOOK" => "album",
        "MUSIC_PAGE_TYPE_PLAYLIST" => "playlist",
        "MUSIC_PAGE_TYPE_ARTIST" or "MUSIC_PAGE_TYPE_USER_CHANNEL" or "MUSIC_PAGE_TYPE_LIBRARY_ARTIST" => "artist",
        _ when IsAlbumId(browseId) => "album",
        _ when browseId.StartsWith("VL", StringComparison.Ordinal) => "playlist",
        _ when browseId.StartsWith("UC", StringComparison.Ordinal) => "artist",
        _ => null, // podcasts, moods and other pages are out of scope
    };

    /// <summary>Library artist pages are "MPLA" + the channel id; the public artist page is the channel id.</summary>
    static string LibraryArtist(string browseId) =>
        browseId.StartsWith("MPLAUC", StringComparison.Ordinal) ? browseId["MPLA".Length..] : browseId;

    static string Subtitle(Track t)
    {
        var parts = new List<string>();
        if (t.Artists.Length > 0) parts.Add(string.Join(", ", t.Artists.Select(a => a.Name)));
        if (t.Album is not null) parts.Add(t.Album.Name);
        return string.Join(" • ", parts);
    }

    /// <summary>Any item in a shelf: a list row or a carousel tile.</summary>
    static Card? AnyItem(JsonElement item)
    {
        var row = item.At("musicResponsiveListItemRenderer");
        if (row.ValueKind == JsonValueKind.Object) return ListItem(row);
        var tile = item.At("musicTwoRowItemRenderer");
        if (tile.ValueKind == JsonValueKind.Object) return TwoRowItem(tile);
        return null;
    }

    static Card[] Cards(JsonElement items) => items.Items().Select(AnyItem).OfType<Card>().ToArray();

    /// <summary>Shelves from a sectionList's contents: carousels and list shelves, skipping everything else.</summary>
    internal static List<Shelf> Shelves(JsonElement contents)
    {
        var shelves = new List<Shelf>();
        foreach (var sec in contents.Items())
        {
            var carousel = sec.At("musicCarouselShelfRenderer");
            var list = sec.At("musicShelfRenderer");
            var (title, items) = carousel.ValueKind == JsonValueKind.Object
                ? (Text(carousel.At("header", "musicCarouselShelfBasicHeaderRenderer", "title")), Cards(carousel.At("contents")))
                : list.ValueKind == JsonValueKind.Object
                    ? (Text(list.At("title")), Cards(list.At("contents")))
                    : ("", []);
            if (items.Length > 0) shelves.Add(new Shelf(title, items));
        }
        return shelves;
    }

    // ---- Pages ------------------------------------------------------------------------------

    static JsonElement SearchShelf(JsonElement root)
    {
        var contents = root.At("contents", "tabbedSearchResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents");
        foreach (var sec in contents.Items())
        {
            var shelf = sec.At("musicShelfRenderer");
            if (shelf.ValueKind == JsonValueKind.Object) return shelf.At("contents");
        }
        return default;
    }

    /// <summary>The rows of one filtered search (songs, albums, artists or playlists).</summary>
    public static Card[] SearchItems(JsonElement root) => Cards(SearchShelf(root));

    public static (List<Shelf> shelves, string? continuation) Home(JsonElement root)
    {
        var list = root.At("contents", "singleColumnBrowseResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer");
        if (list.ValueKind == JsonValueKind.Undefined) list = root.At("continuationContents", "sectionListContinuation");
        var cont = list.At("continuations", 0, "nextContinuationData", "continuation").Str();
        return (Shelves(list.At("contents")), cont.Length > 0 ? cont : null);
    }

    /// <summary>An album or playlist page. The continuation, if any, leads to more playlist tracks.</summary>
    public static (Collection page, string? continuation) Collection(JsonElement root, string browseId)
    {
        var header = root.At("contents", "twoColumnBrowseResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents", 0, "musicResponsiveHeaderRenderer");
        var title = Text(header.At("title"));
        var subtitle = string.Join(" • ", new[] { Text(header.At("subtitle")), Text(header.At("secondSubtitle")) }.Where(s => s.Length > 0));
        var thumb = Thumb(header.At("thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"));
        var (artists, _, _) = Byline(header.At("straplineTextOne", "runs").Items());
        var isAlbum = IsAlbumId(browseId);
        var albumRef = isAlbum ? new Ref(browseId, title) : null;

        var section = root.At("contents", "twoColumnBrowseResultsRenderer", "secondaryContents", "sectionListRenderer");
        var shelf = section.At("contents", 0, "musicShelfRenderer");
        if (shelf.ValueKind == JsonValueKind.Undefined) shelf = section.At("contents", 0, "musicPlaylistShelfRenderer");
        var tracks = Tracks(shelf.At("contents"), albumRef, artists, thumb);

        // Only the shelf's own continuation leads to more tracks. The section-level one leads to
        // "related playlists", which is not wanted here.
        var cont = ContinuationItem(shelf.At("contents"));
        if (cont.Length == 0) cont = shelf.At("continuations", 0, "nextContinuationData", "continuation").Str();
        return (new Collection(isAlbum ? "album" : "playlist", browseId, title, subtitle, thumb, artists.ToArray(), tracks.ToArray(),
            isAlbum ? AudioPlaylistId(header) : null), cont.Length > 0 ? cont : null);
    }

    /// <summary>An album header's audio playlist (OLAK...), from its Play button; null when missing.</summary>
    static string? AudioPlaylistId(JsonElement header)
    {
        foreach (var b in header.At("buttons").Items())
        {
            var id = b.At("musicPlayButtonRenderer", "playNavigationEndpoint", "watchPlaylistEndpoint", "playlistId").Str();
            if (id.Length == 0) id = b.At("musicPlayButtonRenderer", "playNavigationEndpoint", "watchEndpoint", "playlistId").Str();
            if (id.StartsWith("OLAK", StringComparison.Ordinal) && Ids.Browse(id)) return id;
        }
        return null;
    }

    /// <summary>More playlist tracks, from a browse continuation. Shapes differ by API version, so both are tried.</summary>
    public static (List<Track> tracks, string? continuation) MoreTracks(JsonElement root)
    {
        var items = root.At("continuationContents", "musicPlaylistShelfContinuation", "contents");
        var cont = root.At("continuationContents", "musicPlaylistShelfContinuation", "continuations", 0, "nextContinuationData", "continuation").Str();
        if (items.ValueKind == JsonValueKind.Undefined)
        {
            items = root.At("onResponseReceivedActions", 0, "appendContinuationItemsAction", "continuationItems");
            cont = ContinuationItem(items);
        }
        var tracks = Tracks(items, null, [], "");
        return (tracks, cont.Length > 0 ? cont : null);
    }

    static string ContinuationItem(JsonElement items)
    {
        foreach (var it in items.Items())
        {
            var token = it.At("continuationItemRenderer", "continuationEndpoint", "continuationCommand", "token").Str();
            if (token.Length > 0) return token;
        }
        return "";
    }

    static List<Track> Tracks(JsonElement items, Ref? album, List<Ref> fallbackArtists, string fallbackThumb)
    {
        var tracks = new List<Track>();
        foreach (var it in items.Items())
        {
            var t = AnyItem(it)?.Track;
            if (t is null) continue;
            // Album rows have no thumbnail and often no artist: they inherit the album's.
            if (t.Thumb.Length == 0) t = t with { Thumb = fallbackThumb };
            if (t.Artists.Length == 0 && fallbackArtists.Count > 0) t = t with { Artists = fallbackArtists.ToArray() };
            if (album is not null) t = t with { Album = album };
            tracks.Add(t);
        }
        return tracks;
    }

    public static ArtistPage Artist(JsonElement root, string id)
    {
        var header = root.At("header", "musicImmersiveHeaderRenderer");
        if (header.ValueKind == JsonValueKind.Undefined) header = root.At("header", "musicVisualHeaderRenderer");
        var name = Text(header.At("title"));
        var thumb = Thumb(header.At("thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"));
        // Artist banners are wide; the square crop suits tiles better.
        RadioStart? radio = null;
        var radioNav = header.At("startRadioButton", "buttonRenderer", "navigationEndpoint", "watchEndpoint");
        if (radioNav.At("videoId").Str().Length > 0)
            radio = new RadioStart(radioNav.At("videoId").Str(), radioNav.At("playlistId").Str());

        var contents = root.At("contents", "singleColumnBrowseResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents");
        var songs = new List<Track>();
        var shelves = new List<Shelf>();
        foreach (var shelf in Shelves(contents))
        {
            var allSongs = shelf.Items.All(c => c.Track is not null);
            if (songs.Count == 0 && allSongs && shelf.Items.All(c => c.Kind == "song"))
                songs.AddRange(shelf.Items.Select(c => c.Track!));
            else if (shelf.Items.All(c => c.Kind == "artist"))
                shelves.Add(shelf with { Kind = "similar" });
            else
                shelves.Add(shelf);
        }
        return new ArtistPage(id, name, thumb, radio, songs.ToArray(), shelves.ToArray());
    }

    public static RadioResult Radio(JsonElement root)
    {
        var panel = root.At("contents", "singleColumnMusicWatchNextResultsRenderer", "tabbedRenderer", "watchNextTabbedResultsRenderer",
            "tabs", 0, "tabRenderer", "content", "musicQueueRenderer", "content", "playlistPanelRenderer");
        if (panel.ValueKind == JsonValueKind.Undefined) panel = root.At("continuationContents", "playlistPanelContinuation");
        var tracks = panel.At("contents").Items().Select(PanelVideo).OfType<Track>().ToArray();
        var cont = panel.At("continuations", 0, "nextRadioContinuationData", "continuation").Str();
        if (cont.Length == 0) cont = panel.At("continuations", 0, "nextContinuationData", "continuation").Str();
        return new RadioResult(tracks, cont.Length > 0 ? cont : null);
    }

    // ---- Artist albums (the discography page) --------------------------------------------------------

    /// <summary>
    /// The albums carousel's "More" link on an artist page: the first carousel whose more button opens
    /// the discography (MUSIC_PAGE_TYPE_ARTIST_DISCOGRAPHY), which is "Albums" ("Singles &amp; EPs" comes after).
    /// Title is the carousel's title, so the shelf can be replaced. Null when the artist has none.
    /// </summary>
    public static (string Title, string BrowseId, string Params)? ArtistAlbumsLink(JsonElement root) =>
        ArtistDiscographyLinks(root).Cast<(string Title, string BrowseId, string Params)?>().FirstOrDefault();

    /// <summary>Every carousel of an artist page whose "More" link opens a discography (Albums, Singles &amp; EPs), in page order.</summary>
    public static List<(string Title, string BrowseId, string Params)> ArtistDiscographyLinks(JsonElement root)
    {
        var links = new List<(string, string, string)>();
        var contents = root.At("contents", "singleColumnBrowseResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents");
        foreach (var sec in contents.Items())
        {
            var header = sec.At("musicCarouselShelfRenderer", "header", "musicCarouselShelfBasicHeaderRenderer");
            if (header.ValueKind != JsonValueKind.Object) continue;
            var browse = header.At("moreContentButton", "buttonRenderer", "navigationEndpoint", "browseEndpoint");
            if (browse.ValueKind != JsonValueKind.Object) browse = header.At("title", "runs", 0, "navigationEndpoint", "browseEndpoint");
            if (PageType(browse) != "MUSIC_PAGE_TYPE_ARTIST_DISCOGRAPHY") continue;
            var id = browse.At("browseId").Str();
            if (id.Length == 0) continue;
            links.Add((Text(header.At("title")), id, browse.At("params").Str()));
        }
        return links;
    }

    /// <summary>The "Top songs" shelf's title link to the full song playlist (VL...), or "" when there is none.</summary>
    public static string ArtistSongsPlaylist(JsonElement root)
    {
        var contents = root.At("contents", "singleColumnBrowseResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents");
        foreach (var sec in contents.Items())
        {
            var shelf = sec.At("musicShelfRenderer");
            if (shelf.ValueKind != JsonValueKind.Object) continue;
            var id = shelf.At("title", "runs", 0, "navigationEndpoint", "browseEndpoint", "browseId").Str();
            if (id.Length == 0) id = shelf.At("bottomEndpoint", "browseEndpoint", "browseId").Str();
            if (id.StartsWith("VL", StringComparison.Ordinal)) return id;
        }
        return "";
    }

    // ---- Track info and lyrics ----------------------------------------------------------------------

    /// <summary>
    /// Album, artist and lyrics availability of one track, from a `next` response for that video.
    /// LyricsId is the private MPLY browse id (null when the track has no lyrics tab).
    /// </summary>
    public static (TrackInfo Info, string? LyricsId) TrackInfoOf(JsonElement root, string videoId)
    {
        var tabs = root.At("contents", "singleColumnMusicWatchNextResultsRenderer", "tabbedRenderer", "watchNextTabbedResultsRenderer", "tabs");
        var panel = tabs.At(0, "tabRenderer", "content", "musicQueueRenderer", "content", "playlistPanelRenderer", "contents");
        var tracks = panel.Items().Select(PanelVideo).OfType<Track>().ToList();
        var me = tracks.FirstOrDefault(t => t.Id == videoId) ?? tracks.FirstOrDefault();
        string? lyricsId = null;
        foreach (var tab in tabs.Items())
        {
            var id = tab.At("tabRenderer", "endpoint", "browseEndpoint", "browseId").Str();
            if (id.StartsWith("MPLY", StringComparison.Ordinal)) { lyricsId = id; break; }
        }
        var artist = me?.Artists.FirstOrDefault(a => a.Id.Length > 0) ?? me?.Artists.FirstOrDefault();
        return (new TrackInfo(me?.Album, artist, lyricsId is not null), lyricsId);
    }

    /// <summary>The lyrics page: the text and its source line ("Source: Musixmatch"). Null when there is no text.</summary>
    public static Lyrics? LyricsOf(JsonElement root)
    {
        var contents = root.At("contents", "sectionListRenderer", "contents");
        if (contents.ValueKind != JsonValueKind.Array)
            contents = root.At("contents", "singleColumnBrowseResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents");
        foreach (var sec in contents.Items())
        {
            var shelf = sec.At("musicDescriptionShelfRenderer");
            if (shelf.ValueKind != JsonValueKind.Object) continue;
            var text = Text(shelf.At("description")).Trim();
            if (text.Length == 0) continue;
            var source = Text(shelf.At("footer")).Trim();
            return new Lyrics(text, source.Length > 0 ? source : null);
        }
        return null;
    }

    /// <summary>
    /// The tiles of a grid page (the discography) or of its continuation, and the next continuation.
    /// Shapes differ by API version, so the old (continuations) and new (continuationItemRenderer) are tried.
    /// </summary>
    public static (List<Card> cards, string? continuation) Grid(JsonElement root)
    {
        var grid = default(JsonElement);
        foreach (var sec in root.At("contents", "singleColumnBrowseResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents").Items())
        {
            grid = sec.At("gridRenderer");
            if (grid.ValueKind == JsonValueKind.Object) break;
            grid = sec.At("itemSectionRenderer", "contents", 0, "gridRenderer");
            if (grid.ValueKind == JsonValueKind.Object) break;
        }
        if (grid.ValueKind != JsonValueKind.Object) grid = root.At("continuationContents", "gridContinuation");
        var items = grid.At("items");
        if (items.ValueKind == JsonValueKind.Undefined) items = root.At("onResponseReceivedActions", 0, "appendContinuationItemsAction", "continuationItems");
        var cont = grid.At("continuations", 0, "nextContinuationData", "continuation").Str();
        if (cont.Length == 0) cont = ContinuationItem(items);
        return (Cards(items).ToList(), cont.Length > 0 ? cont : null);
    }

    static readonly HashSet<string> NotAlbums = new(StringComparer.OrdinalIgnoreCase) { "EP", "Single" };

    /// <summary>An album tile, not an EP or a single (the subtitle starts with the type: "EP • 2019").</summary>
    public static bool IsFullAlbum(Card c) =>
        c.Kind == "album" && !NotAlbums.Contains(c.Subtitle.Split('•')[0].Trim());
}
