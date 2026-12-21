using System.Text.Json;

namespace Tube.Server;

/// <summary>
/// The marks index: every liked video id and the video ids in each of the account's own playlists, so song
/// rows can show a heart and a playlist mark without a Data API call per row. Built on first use, rebuilt in
/// the background when older than <see cref="MarksTtl"/> (the stale one is served meanwhile); a playlist whose
/// item count did not change keeps its ids, so a rebuild usually costs only the liked pages and one
/// playlists.list. Likes and additions made through Tube update it at once (Google's own lists lag a little),
/// and are replayed over a rebuild for a few minutes.
/// </summary>
public sealed partial class YouTubeData
{
    internal static readonly TimeSpan MarksTtl = TimeSpan.FromMinutes(15);
    static readonly TimeSpan EditReplay = TimeSpan.FromMinutes(5);
    const int MaxLikedIds = 2000;
    const int MaxListIds = 1000;
    const int MaxMarkedPlaylists = 100;
    internal const int MaxMarkQuery = 200;

    sealed class MarkState(int generation, DateTimeOffset at)
    {
        public readonly int Generation = generation;
        public readonly DateTimeOffset At = at;
        public HashSet<string> Liked = [];
        /// <summary>Playlist id (no VL) to its item count (-1 = unknown, refetched next time) and video ids.</summary>
        public Dictionary<string, (int Count, HashSet<string> Ids)> Lists = [];
    }

    /// <summary>A change made through Tube: a like (Playlist null) or an addition to a playlist.</summary>
    sealed record Edit(string? Playlist, string VideoId, bool On, DateTimeOffset At);

    readonly object markGate = new();
    MarkState? marks;
    Task<MarkState>? building;
    readonly List<Edit> edits = [];

    DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    /// <summary>The current index: built when missing (waits), refreshed in the background when stale.</summary>
    async Task<MarkState> MarkStateNow()
    {
        Task<MarkState>? wait = null;
        MarkState? cur;
        lock (markGate)
        {
            var gen = auth.Generation;
            cur = marks is not null && marks.Generation == gen ? marks : null;
            if (cur is null) marks = null;
            if ((cur is null || Now - cur.At > MarksTtl) && building is null)
            {
                var prev = cur;
                building = Task.Run(() => BuildMarks(prev, gen));
                // A background refresh that fails is only logged by nobody: the stale index stays.
                if (cur is not null) building.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            }
            if (cur is null) wait = building;
        }
        return wait is not null ? await wait! : cur!;
    }

    async Task<MarkState> BuildMarks(MarkState? prev, int gen)
    {
        try
        {
            var likedTask = Pages("videos?part=id&myRating=like&maxResults=50", MaxLikedIds, v => v.At("id").Str() is { Length: 11 } id ? id : null);
            var mine = await Mine();
            var liked = await likedTask;
            var lists = new Dictionary<string, (int, HashSet<string>)>();
            using var slots = new SemaphoreSlim(4);
            var fetched = await Task.WhenAll(mine.Take(MaxMarkedPlaylists).Select(async p =>
            {
                var id = Bare(p.Card.Id);
                if (p.Count >= 0 && prev is not null)
                    lock (markGate)
                        if (prev.Lists.TryGetValue(id, out var old) && old.Count == p.Count) return (id, old.Count, old.Ids);
                await slots.WaitAsync();
                try { return (id, p.Count, await ListIds(id)); }
                catch (UpstreamException) { return (id, -1, new HashSet<string>()); }
                finally { slots.Release(); }
            }));
            foreach (var (id, count, ids) in fetched) lists[id] = (count, ids);
            var state = new MarkState(gen, Now) { Liked = [.. liked], Lists = lists };
            lock (markGate)
            {
                // What Tube changed lately may not be in Google's answers yet.
                edits.RemoveAll(e => Now - e.At > EditReplay);
                foreach (var e in edits) Apply(state, e);
                if (auth.Generation == gen) marks = state;
                building = null;
            }
            return state;
        }
        catch
        {
            lock (markGate) building = null;
            throw;
        }
    }

    async Task<HashSet<string>> ListIds(string playlistId)
    {
        var ids = await Pages($"playlistItems?part=contentDetails&playlistId={Uri.EscapeDataString(playlistId)}&maxResults=50", MaxListIds,
            it => it.At("contentDetails", "videoId").Str() is { Length: 11 } v ? v : null);
        return [.. ids];
    }

    static void Apply(MarkState s, Edit e)
    {
        if (e.Playlist is null)
        {
            if (e.On) s.Liked.Add(e.VideoId);
            else s.Liked.Remove(e.VideoId);
            return;
        }
        if (!s.Lists.TryGetValue(e.Playlist, out var l)) s.Lists[e.Playlist] = l = (0, []);
        if (e.On && l.Ids.Add(e.VideoId) && l.Count >= 0) s.Lists[e.Playlist] = (l.Count + 1, l.Ids);
    }

    void Record(Edit e)
    {
        lock (markGate)
        {
            edits.Add(e);
            if (marks is not null && marks.Generation == auth.Generation) Apply(marks, e);
        }
    }

    void MarkLiked(string videoId, bool liked) => Record(new Edit(null, videoId, liked, Now));

    void MarkAdded(string playlistId, string videoId) => Record(new Edit(Bare(playlistId), videoId, true, Now));

    /// <summary>A new playlist starts empty (count 0), so the next rebuild does not refetch it for nothing.</summary>
    void MarkCreated(string playlistId)
    {
        lock (markGate)
            if (marks is not null && !marks.Lists.ContainsKey(playlistId)) marks.Lists[playlistId] = (0, []);
    }

    /// <summary>Which of <paramref name="ids"/> are liked, and which are in one of the account's playlists.</summary>
    public async Task<MarksResult> Marks(IReadOnlyCollection<string> ids)
    {
        var s = await MarkStateNow();
        lock (markGate)
        {
            var liked = ids.Where(s.Liked.Contains).Distinct().ToArray();
            var inList = ids.Where(id => s.Lists.Values.Any(l => l.Ids.Contains(id))).Distinct().ToArray();
            return new MarksResult(liked, inList);
        }
    }

    /// <summary>Playlist id (no VL) to whether it holds the video, for the playlists the index knows; empty when it cannot be built.</summary>
    async Task<Dictionary<string, bool>> KnownMembership(string videoId)
    {
        MarkState s;
        try { s = await MarkStateNow(); }
        catch (Exception e) when (e is UpstreamException or HttpRequestException or TaskCanceledException or JsonException) { return []; }
        lock (markGate)
            return s.Lists.Where(kv => kv.Value.Count >= 0).ToDictionary(kv => kv.Key, kv => kv.Value.Ids.Contains(videoId));
    }
}
