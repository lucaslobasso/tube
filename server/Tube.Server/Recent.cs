using System.Text.Json;

namespace Tube.Server;

/// <summary>One thing played lately: a track, or a collection (album, playlist, artist radio).</summary>
public sealed record RecentEntry(string Kind, string Id, string Title, string Subtitle, string Image, long At);

/// <summary>POST /api/recent body (the client sends the artwork's own Google URL, not the local proxy URL).</summary>
public sealed record RecentBody(string? Kind, string? Id, string? Title, string? Subtitle, string? Image);

/// <summary>recent.json: the entries per bucket ("" = everyone / no users, else a transit user's name), newest first.</summary>
public sealed record RecentFile(Dictionary<string, RecentEntry[]> Buckets);

/// <summary>The Data API has no play history, so Tube keeps its own: what the clients started, for the TV's Smart Hub tiles.</summary>
public sealed class RecentStore(string dir, TimeProvider? clock = null)
{
    public const int Cap = 30;
    public static readonly string[] Kinds = ["track", "album", "playlist", "artist"];

    readonly object gate = new();
    readonly TimeProvider time = clock ?? TimeProvider.System;
    Dictionary<string, RecentEntry[]>? loaded;

    string FilePath => Path.Combine(dir, "recent.json");

    /// <summary>The bucket a request writes to: a transit user's own, else the shared one ("device" = the TV / Windows device key).</summary>
    public static string Bucket(string? user) => string.IsNullOrEmpty(user) || user == "device" ? "" : user;

    /// <summary>Validates a client body; null when it is not acceptable.</summary>
    public static RecentEntry? Clean(RecentBody? b, long now)
    {
        if (b?.Kind is null || b.Id is null || b.Title is null || !Kinds.Contains(b.Kind)) return null;
        var id = b.Kind == "playlist" ? YouTubeData.Bare(b.Id) : b.Id;
        if (!(b.Kind == "track" ? Ids.Video(id) : Ids.Browse(id))) return null;
        var title = Trim(b.Title, 200);
        if (title.Length == 0) return null;
        var image = (b.Image ?? "").Trim();
        if (image.Length > 0 && (image.Length > 2048 || !Images.Allowed(image, out _))) image = "";
        return new RecentEntry(b.Kind, id, title, Trim(b.Subtitle ?? "", 200), image, now);
    }

    static string Trim(string s, int max)
    {
        s = s.Trim();
        return s.Length > max ? s[..max] : s;
    }

    Dictionary<string, RecentEntry[]> Load()
    {
        if (loaded is not null) return loaded;
        try
        {
            if (File.Exists(FilePath))
                loaded = JsonSerializer.Deserialize(File.ReadAllBytes(FilePath), TubeJson.Default.RecentFile)?.Buckets;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { /* start empty */ }
        return loaded ??= [];
    }

    /// <summary>Adds an entry newest first, one per kind + id, at most Cap.</summary>
    public void Add(string bucket, RecentEntry entry)
    {
        lock (gate)
        {
            var all = Load();
            var list = all.TryGetValue(bucket, out var cur) ? cur : Array.Empty<RecentEntry>();
            var fresh = entry with { At = time.GetUtcNow().ToUnixTimeSeconds() };
            all[bucket] = new[] { fresh }.Concat(list.Where(e => !(e.Kind == entry.Kind && e.Id == entry.Id))).Take(Cap).ToArray();
            Save(all);
        }
    }

    /// <summary>A home card for an entry: a track plays (its radio), the rest open their page. LM is Liked music.</summary>
    public static Card ToCard(RecentEntry e) => e.Kind switch
    {
        "track" => new Card("song", e.Id, e.Title, e.Subtitle, e.Image,
            new Track(e.Id, e.Title, e.Subtitle.Length > 0 ? [new Ref("", e.Subtitle)] : [], null, 0, e.Image)),
        "album" => new Card("album", e.Id, e.Title, e.Subtitle, e.Image, null),
        "artist" => new Card("artist", e.Id, e.Title, e.Subtitle, e.Image, null),
        _ => new Card("playlist", e.Id, e.Title, e.Subtitle, e.Image, null),
    };

    /// <summary>One bucket, or (null bucket) everybody's merged by time.</summary>
    public RecentEntry[] List(string? bucket)
    {
        lock (gate)
        {
            var all = Load();
            if (bucket is not null) return all.TryGetValue(bucket, out var l) ? l : Array.Empty<RecentEntry>();
            return all.Values.SelectMany(x => x).OrderByDescending(e => e.At)
                .DistinctBy(e => e.Kind + "|" + e.Id).Take(Cap).ToArray();
        }
    }

    void Save(Dictionary<string, RecentEntry[]> all)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(new RecentFile(all), TubeJson.Default.RecentFile));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("recent: cannot save " + FilePath + ": " + e.Message); }
    }
}
