using System.Text.Json.Serialization;

namespace Tube.Server;

// Neutral types the clients see. Nothing YouTube-specific leaks past the parsers.

/// <summary>A link to an artist or album: id may be empty when YouTube gave only a name.</summary>
public sealed record Ref(string Id, string Name);

public sealed record Track(string Id, string Title, Ref[] Artists, Ref? Album, int Duration, string Thumb);

/// <summary>Something to open or play from a grid. Kind is song, video, album, playlist or artist.</summary>
public sealed record Card(string Kind, string Id, string Title, string Subtitle, string Thumb, Track? Track);

/// <summary>
/// A row of cards. Kind (optional) says what the shelf is: on an artist page "albums" is the full album
/// list (EPs and singles left out), "singles" the EPs and singles, "similar" the related artists; on the signed-in home "liked", "playlists", "artists".
/// Open (optional) is a playlist id that opens the whole list (e.g. "LM" for liked songs).
/// </summary>
public sealed record Shelf(string Title, Card[] Items, string? Kind = null, string? Open = null);

public sealed record SearchResult(Track[] Songs, Card[] Albums, Card[] Artists, Card[] Playlists);

public sealed record HomeResult(Shelf[] Shelves);

/// <summary>An album or a playlist. AudioPlaylistId: an album's OLAK... playlist (what YouTube Music saves to the library).</summary>
public sealed record Collection(string Kind, string Id, string Title, string Subtitle, string Thumb, Ref[] Artists, Track[] Tracks, string? AudioPlaylistId = null);

public sealed record RadioStart(string VideoId, string PlaylistId);

public sealed record ArtistPage(string Id, string Name, string Thumb, RadioStart? Radio, Track[] Songs, Shelf[] Shelves);

public sealed record RadioResult(Track[] Tracks, string? Continuation);

/// <summary>
/// Account is "anonymous", "pending", "signedIn" or "expired"; AccountName only when known.
/// AccountLogin: Google sign-in is configured (TUBE_GOOGLE_CLIENT_ID / TUBE_GOOGLE_CLIENT_SECRET).
/// </summary>
public sealed record InfoResponse(string Name, string Version, bool Extractor, string Account = "anonymous", string? AccountName = null, bool AccountLogin = false);

/// <summary>
/// GET /api/account. State: "anonymous", "pending" (UserCode / VerificationUrl / ExpiresAt, unix seconds,
/// are set: the user enters the code there), "signedIn" or "expired" (sign in again). Error: why the last
/// sign-in did not finish (e.g. "access_denied", "expired_token").
/// </summary>
public sealed record AccountInfo(string State, string? Name, string? UserCode, string? VerificationUrl, long? ExpiresAt, string? Error, bool LoginAvailable);

/// <summary>What is kept in TUBE_DATA/google.json. Expired: Google refused the refresh token.</summary>
public sealed record GoogleToken(string RefreshToken, string? Name, bool Expired = false);

/// <summary>The signed-in library. Sections that did not load are empty.</summary>
public sealed record LibraryResult(Card[] Playlists, Track[] Liked, Card[] Albums, Card[] Artists, Track[] History);

/// <summary>A playlist the account can add to. Contains: the video is already in it.</summary>
public sealed record PlaylistOption(string Id, string Title, string Thumb, bool Contains);

public sealed record PlaylistOptions(PlaylistOption[] Playlists);

/// <summary>"like", "dislike" or "none".</summary>
public sealed record RatingBody(string Rating);

public sealed record AddBody(string VideoId);

public sealed record CreateBody(string Title, string? VideoId);

public sealed record CreatedPlaylist(string Id);

/// <summary>GET /api/track/{id}: where a track belongs and whether lyrics exist (GET /api/lyrics/{id}).</summary>
public sealed record TrackInfo(Ref? Album, Ref? Artist, bool Lyrics);

/// <summary>GET /api/lyrics/{id}. Source is the provider line, e.g. "Source: Musixmatch".</summary>
public sealed record Lyrics(string Text, string? Source);

public sealed record ErrorResponse(string Error);

/// <summary>GET /api/marks: which of the asked video ids are liked, and which are in one of the account's own playlists.</summary>
public sealed record MarksResult(string[] Liked, string[] InPlaylist);

/// <summary>GET /api/artist/{id}/liked: the account's liked songs by that artist.</summary>
public sealed record TrackListResult(Track[] Tracks);

/// <summary>GET /api/album/{id}/saved and the POST body of /api/album/{id}/save.</summary>
public sealed record SavedBody(bool? Saved);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SearchResult))]
[JsonSerializable(typeof(HomeResult))]
[JsonSerializable(typeof(Collection))]
[JsonSerializable(typeof(ArtistPage))]
[JsonSerializable(typeof(RadioResult))]
[JsonSerializable(typeof(TrackInfo))]
[JsonSerializable(typeof(Lyrics))]
[JsonSerializable(typeof(InfoResponse))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(LibraryResult))]
[JsonSerializable(typeof(PlaylistOptions))]
[JsonSerializable(typeof(RatingBody))]
[JsonSerializable(typeof(AddBody))]
[JsonSerializable(typeof(CreateBody))]
[JsonSerializable(typeof(CreatedPlaylist))]
[JsonSerializable(typeof(AccountInfo))]
[JsonSerializable(typeof(GoogleToken))]
[JsonSerializable(typeof(RecentBody))]
[JsonSerializable(typeof(RecentFile))]
[JsonSerializable(typeof(MarksResult))]
[JsonSerializable(typeof(TrackListResult))]
[JsonSerializable(typeof(SavedBody))]
public partial class TubeJson : JsonSerializerContext;
