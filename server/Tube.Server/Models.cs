using System.Text.Json.Serialization;

namespace Tube.Server;

// Neutral types the clients see. Nothing YouTube-specific leaks past the parsers.

/// <summary>A link to an artist or album: id may be empty when YouTube gave only a name.</summary>
public sealed record Ref(string Id, string Name);

public sealed record Track(string Id, string Title, Ref[] Artists, Ref? Album, int Duration, string Thumb);

/// <summary>Something to open or play from a grid. Kind is song, video, album, playlist or artist.</summary>
public sealed record Card(string Kind, string Id, string Title, string Subtitle, string Thumb, Track? Track);

public sealed record Shelf(string Title, Card[] Items);

public sealed record SearchResult(Track[] Songs, Card[] Albums, Card[] Artists, Card[] Playlists);

public sealed record HomeResult(Shelf[] Shelves);

/// <summary>An album or a playlist.</summary>
public sealed record Collection(string Kind, string Id, string Title, string Subtitle, string Thumb, Ref[] Artists, Track[] Tracks);

public sealed record RadioStart(string VideoId, string PlaylistId);

public sealed record ArtistPage(string Id, string Name, string Thumb, RadioStart? Radio, Track[] Songs, Shelf[] Shelves);

public sealed record RadioResult(Track[] Tracks, string? Continuation);

/// <summary>Account is "anonymous", "signedIn" or "expired"; AccountName only when signed in and known.</summary>
public sealed record InfoResponse(string Name, string Version, bool Extractor, string Account = "anonymous", string? AccountName = null);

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

public sealed record ErrorResponse(string Error);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SearchResult))]
[JsonSerializable(typeof(HomeResult))]
[JsonSerializable(typeof(Collection))]
[JsonSerializable(typeof(ArtistPage))]
[JsonSerializable(typeof(RadioResult))]
[JsonSerializable(typeof(InfoResponse))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(LibraryResult))]
[JsonSerializable(typeof(PlaylistOptions))]
[JsonSerializable(typeof(RatingBody))]
[JsonSerializable(typeof(AddBody))]
[JsonSerializable(typeof(CreateBody))]
[JsonSerializable(typeof(CreatedPlaylist))]
public partial class TubeJson : JsonSerializerContext;
