using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Tube.Windows;

/// <summary>
/// Discord Rich Presence ("Listening to Tube") over Discord's local IPC pipe, no library: a handshake with the
/// Application ID, then SET_ACTIVITY frames. Everything runs on one background loop; Update and Clear only
/// store the latest state and never block or throw. Failures are silent: no Discord, no presence.
/// While idle nothing is scheduled; a missing or dropped pipe is retried every 30 s only while music plays.
/// </summary>
sealed class DiscordPresence : IDisposable
{
    sealed record Activity(string Details, string? State, long Start, long End, string? Image, string? ImageText);

    sealed class Conn(NamedPipeClientStream pipe)
    {
        public readonly NamedPipeClientStream Pipe = pipe;
        public readonly SemaphoreSlim WriteLock = new(1, 1);
        public readonly TaskCompletionSource<bool> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    const int MaxFrame = 64 * 1024;
    const string Pad = "\u200b"; // Discord wants 2..128 characters

    readonly string clientId;
    readonly string pipeBase;
    readonly TimeSpan retry, debounce;
    readonly CancellationTokenSource cts = new();
    readonly SemaphoreSlim wake = new(0, 1);
    readonly object gate = new();
    readonly Queue<DateTime> sends = new();
    readonly Task loop;
    Activity? want;      // what should be shown now (null: nothing)
    Activity? sent;      // what Discord has (null: nothing, or after a reconnect)
    Conn? conn;
    bool disposed, fatal;

    public DiscordPresence(string clientId) : this(clientId, "discord-ipc-", TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1)) { }

    /// <param name="pipeBase">Pipe name without the digit, so a test can use a fake server.</param>
    internal DiscordPresence(string clientId, string pipeBase, TimeSpan retry, TimeSpan debounce)
    {
        this.clientId = clientId.Trim();
        this.pipeBase = pipeBase;
        this.retry = retry;
        this.debounce = debounce;
        loop = Task.Run(Run);
    }

    /// <summary>The page's player state. Paused or without a title clears; loading while playing keeps what is shown (no flicker between tracks).</summary>
    public void Update(bool playing, bool loading, string? title, string? artist, string? album, string? thumb, double position, double duration)
    {
        try
        {
            lock (gate)
            {
                if (disposed || fatal || (playing && loading)) return;
                var a = playing ? Build(title, artist, album, thumb, position, duration) : null;
                if (a is null && want is null) return;
                want = a;
            }
            Wake();
        }
        catch { /* never affects the app */ }
    }

    public void Clear() => Update(false, false, null, null, null, null, 0, 0);

    void Wake()
    {
        try { wake.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
    }

    static Activity? Build(string? title, string? artist, string? album, string? thumb, double position, double duration)
    {
        var details = Text(title);
        if (details is null) return null;
        if (!(duration > 0) || double.IsInfinity(duration)) duration = 0;
        if (!(position > 0)) position = 0;
        if (duration > 0 && position > duration) position = duration;
        // Computed now, when the state arrives, not when it is sent.
        var start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - (long)(position * 1000);
        var image = thumb is { Length: <= 256 } && thumb.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? thumb : null;
        return new Activity(details, Text(artist), start, duration > 0 ? start + (long)(duration * 1000) : 0, image, Text(album));
    }

    /// <summary>Trimmed, at most 128 UTF-16 chars (never inside a surrogate pair), at least 2; null when empty.</summary>
    static string? Text(string? s)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        if (s.Length > 128) s = s[..(char.IsHighSurrogate(s[127]) ? 127 : 128)];
        return s.Length < 2 ? s + Pad : s;
    }

    static bool Same(Activity? a, Activity? b) =>
        a is null || b is null ? a is null && b is null
        : a.Details == b.Details && a.State == b.State && a.Image == b.Image && a.ImageText == b.ImageText
          && (a.End == 0) == (b.End == 0) && Math.Abs(a.Start - b.Start) < 1500;

    // ---- loop -----------------------------------------------------------------------------

    async Task Run()
    {
        var ct = cts.Token;
        try
        {
            while (true)
            {
                await wake.WaitAsync(ct).ConfigureAwait(false);
                await Task.Delay(debounce, ct).ConfigureAwait(false); // later updates replace `want`: only the latest goes out
                await Apply(ct).ConfigureAwait(false);
            }
        }
        catch { /* cancelled, or Discord misbehaved: stay silent */ }
    }

    Activity? Want() { lock (gate) return fatal || disposed ? null : want; }

    async Task Apply(CancellationToken ct)
    {
        try
        {
            while (conn is null)
            {
                if (Want() is null) { sent = null; return; }
                if (await Connect(ct).ConfigureAwait(false)) break;
                // Retry only while something plays; a pause (or a Discord restart wake) ends the wait.
                var until = DateTime.UtcNow + retry;
                while (DateTime.UtcNow < until)
                {
                    var left = until - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero || !await wake.WaitAsync(left, ct).ConfigureAwait(false)) break;
                    if (Want() is null) return;
                }
                if (fatal) return;
            }
            // 5 updates per 20 s: wait for room, then send whatever is newest.
            while (true)
            {
                var now = DateTime.UtcNow;
                while (sends.Count > 0 && now - sends.Peek() >= TimeSpan.FromSeconds(20)) sends.Dequeue();
                if (sends.Count < 5) break;
                await Task.Delay(sends.Peek() + TimeSpan.FromSeconds(20) - now, ct).ConfigureAwait(false);
            }
            var a = Want();
            var c = conn;
            if (c is null || Same(a, sent)) return;
            if (!await Send(c, 1, Frame(a), false, ct).ConfigureAwait(false)) return;
            sent = a;
            sends.Enqueue(DateTime.UtcNow);
        }
        catch (OperationCanceledException) { throw; }
        catch { /* a failed pipe is dropped by its read loop; the next update retries */ }
    }

    async Task<bool> Connect(CancellationToken ct)
    {
        if (string.IsNullOrEmpty(clientId)) return false;
        for (var i = 0; i < 10; i++)
        {
            ct.ThrowIfCancellationRequested();
            var pipe = new NamedPipeClientStream(".", pipeBase + i, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(100, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { pipe.Dispose(); throw; }
            catch { pipe.Dispose(); continue; } // no such pipe, or busy: try the next
            var c = new Conn(pipe);
            _ = Task.Run(() => Read(c));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(3000);
            try
            {
                var hello = Encoding.UTF8.GetBytes("{\"v\":1,\"client_id\":" + JsonSerializer.Serialize(clientId) + "}");
                if (await Send(c, 0, hello, true, limit.Token).ConfigureAwait(false)
                    && await c.Ready.Task.WaitAsync(limit.Token).ConfigureAwait(false)) // the READY dispatch
                {
                    lock (gate) { if (disposed) { c.Pipe.Dispose(); return false; } conn = c; sent = null; }
                    return true;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* handshake timed out */ }
            c.Pipe.Dispose();
            if (fatal) return false;
        }
        return false;
    }

    static byte[] Frame(Activity? a)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("cmd", "SET_ACTIVITY");
            w.WriteStartObject("args");
            w.WriteNumber("pid", Environment.ProcessId);
            if (a is not null)
            {
                w.WriteStartObject("activity");
                w.WriteNumber("type", 2); // Listening
                w.WriteNumber("status_display_type", 2); // the member list shows `details` (the song)
                w.WriteString("details", a.Details);
                if (a.State is not null) w.WriteString("state", a.State);
                w.WriteStartObject("timestamps");
                w.WriteNumber("start", a.Start);
                if (a.End > 0) w.WriteNumber("end", a.End);
                w.WriteEndObject();
                if (a.Image is not null || a.ImageText is not null)
                {
                    w.WriteStartObject("assets");
                    if (a.Image is not null) w.WriteString("large_image", a.Image);
                    if (a.ImageText is not null) w.WriteString("large_text", a.ImageText);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            w.WriteEndObject();
            w.WriteString("nonce", Guid.NewGuid().ToString());
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    /// <summary>One frame: int32 opcode, int32 length (little endian), UTF-8 JSON. `force` writes even after Dispose started (the final clear).</summary>
    async Task<bool> Send(Conn c, int op, byte[] json, bool force, CancellationToken ct)
    {
        var buf = new byte[8 + json.Length];
        BinaryPrimitives.WriteInt32LittleEndian(buf, op);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4), json.Length);
        json.CopyTo(buf, 8);
        await c.WriteLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (disposed && !force) return false;
            await c.Pipe.WriteAsync(buf, ct).ConfigureAwait(false);
            await c.Pipe.FlushAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch { c.Pipe.Dispose(); return false; } // the read loop notices and reports the loss
        finally { c.WriteLock.Release(); }
    }

    // ---- reading ----------------------------------------------------------------------------

    async Task Read(Conn c)
    {
        var ct = cts.Token;
        var head = new byte[8];
        try
        {
            while (true)
            {
                await Fill(c.Pipe, head, ct).ConfigureAwait(false);
                var op = BinaryPrimitives.ReadInt32LittleEndian(head);
                var len = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4));
                if (len < 0 || len > MaxFrame) break; // not Discord, or garbage
                var body = new byte[len];
                await Fill(c.Pipe, body, ct).ConfigureAwait(false);
                if (op == 3) { await Send(c, 4, body, true, ct).ConfigureAwait(false); continue; } // ping: echo as pong
                if (op == 2) { Failed(body); break; }
                if (op != 1) continue;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    var evt = doc.RootElement.TryGetProperty("evt", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                    if (evt == "READY") c.Ready.TrySetResult(true);
                    else if (evt == "ERROR" && !c.Ready.Task.IsCompleted) Failed(body); // later 4000s are bad payloads, not a bad id
                }
                catch (JsonException) { }
            }
        }
        catch { /* pipe closed, Discord quit or restarted */ }
        finally { Lost(c); }
    }

    static async Task Fill(Stream s, byte[] buf, CancellationToken ct)
    {
        for (var n = 0; n < buf.Length;)
        {
            var r = await s.ReadAsync(buf.AsMemory(n), ct).ConfigureAwait(false);
            if (r == 0) throw new EndOfStreamException();
            n += r;
        }
    }

    /// <summary>A close frame or ERROR with code 4000 is Discord rejecting our Application ID: stop until the next start.</summary>
    void Failed(byte[] body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            if (r.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object) r = d;
            if (r.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number && code.GetInt32() == 4000)
                lock (gate) { fatal = true; want = null; }
        }
        catch { }
    }

    /// <summary>The pipe ended. Forget it and, if music is playing, wake the loop to reconnect and resend.</summary>
    void Lost(Conn c)
    {
        bool again;
        lock (gate)
        {
            if (conn == c) { conn = null; sent = null; }
            again = want is not null && !fatal && !disposed;
        }
        c.Ready.TrySetResult(false);
        try { c.Pipe.Dispose(); } catch { }
        if (again) Wake();
    }

    // ---- shutdown ----------------------------------------------------------------------------

    /// <summary>Clears the presence (at most about 500 ms, off the caller's context) and closes the pipe.</summary>
    public void Dispose()
    {
        Conn? c;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            want = null;
            c = conn;
        }
        try
        {
            if (c is not null && sent is not null)
                Task.Run(async () =>
                {
                    using var limit = new CancellationTokenSource(400);
                    await Send(c, 1, Frame(null), true, limit.Token).ConfigureAwait(false);
                }).Wait(500);
        }
        catch { }
        try { cts.Cancel(); } catch { }
        try { c?.Pipe.Dispose(); } catch { }
        try { loop.Wait(200); } catch { }
    }
}
