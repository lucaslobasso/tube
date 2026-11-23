using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tube.Server;

// Remote log: clients (the TV above all, which has no devtools) POST their diagnostics here.
// Each entry goes to stdout as `tvlog <device> <level> <tag>: <msg>`, so
// `docker logs tube | grep tvlog` shows them. Tube has no user auth (the YouTube account belongs to the
// server), so POST /api/log is open on the LAN like the rest of the API: entries are cleaned and capped, the rate limit is per remote
// IP, and there is no endpoint that reads the log back (the last 500 are kept for tests only).

public sealed record LogEntryIn(long? T, string? Level, string? Tag, string? Msg);
public sealed record LogBody(string? Device, List<LogEntryIn>? Entries);
/// <summary>One kept entry. At = server time (ISO 8601), Client = remote IP, T = the client's clock (ms since the epoch).</summary>
public sealed record LogLine(string At, string Client, string Device, string Level, string Tag, string Msg, long? T);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(LogBody))]
internal sealed partial class RemoteLogJson : JsonSerializerContext;

public sealed class RemoteLog
{
    public const int Capacity = 500;
    public const int MaxEntriesPerPost = 50;
    public const int MaxBodyBytes = 64 * 1024;
    public const int MaxMsg = 1000;
    public const int MaxTag = 24;
    public const int MaxDevice = 48;
    /// <summary>Entries one client (remote IP) may send per minute; the rest are dropped (and the drop is logged once).</summary>
    public const int PerClientPerMinute = 300;

    private readonly Queue<LogLine> _ring = new();
    private readonly Dictionary<string, (long Minute, int Count, bool Warned)> _rate = new();
    private readonly object _lock = new();
    private readonly TextWriter _out;
    private readonly Func<DateTimeOffset> _now;

    public RemoteLog(TextWriter? output = null, Func<DateTimeOffset>? now = null)
    {
        _out = output ?? Console.Out;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Control characters become spaces, then trimmed and cut to <paramref name="max"/> characters.</summary>
    public static string Clean(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(Math.Min(s.Length, max + 1));
        foreach (var ch in s)
        {
            sb.Append(char.IsControl(ch) ? ' ' : ch);
            if (sb.Length > max) break;
        }
        var r = sb.ToString().Trim();
        return r.Length > max ? r[..(max - 1)] + "…" : r;
    }

    /// <summary>A grep-friendly device name: letters, digits, '.', '_' and '-' only (spaces become '_').</summary>
    public static string CleanDevice(string? s)
    {
        var sb = new StringBuilder();
        foreach (var ch in (s ?? "").Trim())
        {
            if (sb.Length >= MaxDevice) break;
            sb.Append(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_');
        }
        return sb.Length == 0 ? "unknown" : sb.ToString();
    }

    public static string CleanTag(string? s)
    {
        var sb = new StringBuilder();
        foreach (var ch in (s ?? "").ToLowerInvariant())
        {
            if (sb.Length >= MaxTag) break;
            if (char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_') sb.Append(ch);
        }
        return sb.Length == 0 ? "app" : sb.ToString();
    }

    public static string CleanLevel(string? s) => s is "info" or "warn" or "error" ? s : "info";

    /// <summary>Checks a POST body. Returns the error text for a 400, or null.</summary>
    public static string? Validate(LogBody? body)
    {
        if (body is null) return "body required";
        if (body.Entries is null) return "entries required";
        if (body.Entries.Count > MaxEntriesPerPost) return $"at most {MaxEntriesPerPost} entries per request";
        foreach (var e in body.Entries)
        {
            if (e is null) return "null entry";
            if (e.Msg is null) return "every entry needs msg";
        }
        return null;
    }

    /// <summary>Keeps and prints a validated body's entries. Returns how many were taken (the rest hit the rate cap).</summary>
    public int Add(string client, LogBody body)
    {
        var device = CleanDevice(body.Device);
        var now = _now();
        var minute = now.ToUnixTimeSeconds() / 60;
        var at = now.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
        var taken = 0;
        lock (_lock)
        {
            (long Minute, int Count, bool Warned) r = _rate.TryGetValue(client, out var cur) && cur.Minute == minute ? cur : (minute, 0, false);
            foreach (var e in body.Entries!)
            {
                if (r.Count >= PerClientPerMinute)
                {
                    if (!r.Warned)
                    {
                        r.Warned = true;
                        Keep(new LogLine(at, client, device, "warn", "rlog", $"rate limit: more than {PerClientPerMinute} entries this minute, dropping the rest", null));
                    }
                    continue;
                }
                r.Count++;
                taken++;
                Keep(new LogLine(at, client, device, CleanLevel(e.Level), CleanTag(e.Tag), Clean(e.Msg, MaxMsg), e.T));
            }
            _rate[client] = r;
            if (_rate.Count > 1000) _rate.Clear();
        }
        return taken;
    }

    private void Keep(LogLine line)
    {
        _ring.Enqueue(line);
        while (_ring.Count > Capacity) _ring.Dequeue();
        try { _out.WriteLine($"tvlog {line.Device} {line.Level} {line.Tag}: {line.Msg}"); } catch { /* stdout gone */ }
    }

    /// <summary>The kept entries, oldest first.</summary>
    public List<LogLine> Snapshot()
    {
        lock (_lock) return [.. _ring];
    }
}

public static class RemoteLogEndpoints
{
    public static void MapRemoteLog(this RouteGroupBuilder api)
    {
        api.MapPost("/log", async (HttpContext http, RemoteLog log) =>
        {
            if (http.Request.ContentLength is > RemoteLog.MaxBodyBytes) return Fail(413, "body too large");
            // Read at most MaxBodyBytes + 1, so a chunked body cannot be bigger than the cap either.
            var buf = new byte[RemoteLog.MaxBodyBytes + 1];
            var len = 0;
            int n;
            while (len < buf.Length && (n = await http.Request.Body.ReadAsync(buf.AsMemory(len, buf.Length - len), http.RequestAborted)) > 0) len += n;
            if (len > RemoteLog.MaxBodyBytes) return Fail(413, "body too large");
            LogBody? body;
            try
            {
                body = JsonSerializer.Deserialize(buf.AsSpan(0, len), RemoteLogJson.Default.LogBody);
            }
            catch (JsonException)
            {
                return Fail(400, "invalid JSON");
            }
            var error = RemoteLog.Validate(body);
            if (error is not null) return Fail(400, error);
            log.Add(http.Connection.RemoteIpAddress?.ToString() ?? "unknown", body!);
            return Results.NoContent();
        });
    }

    private static IResult Fail(int status, string why) =>
        Results.Json(new ErrorResponse(why), TubeJson.Default.ErrorResponse, statusCode: status);
}
