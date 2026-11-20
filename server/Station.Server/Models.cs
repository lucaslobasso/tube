using System.Text.Json.Serialization;

namespace Station.Server;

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

public sealed record InfoResponse(string Name, string Version, bool Extractor);

public sealed record ErrorResponse(string Error);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SearchResult))]
[JsonSerializable(typeof(HomeResult))]
[JsonSerializable(typeof(Collection))]
[JsonSerializable(typeof(ArtistPage))]
[JsonSerializable(typeof(RadioResult))]
[JsonSerializable(typeof(InfoResponse))]
[JsonSerializable(typeof(ErrorResponse))]
public partial class StationJson : JsonSerializerContext;
