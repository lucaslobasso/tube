using System.Security.Cryptography;
using System.Text;

namespace Tube.Server;

/// <summary>The youtube.com cookies of a signed-in YouTube Music session.</summary>
public sealed record Session(string Cookie, string Sapisid);

/// <summary>
/// The optional YouTube Music account: a Netscape cookies.txt (TUBE_COOKIES), only ever read, and
/// re-read when its modification time changes (no restart needed after refreshing it). Cookie
/// values never leave this class except as request headers to music.youtube.com; never log them.
/// </summary>
public sealed class Account(string? path, TimeProvider? clock = null)
{
    public const string Origin = "https://music.youtube.com";

    readonly TimeProvider time = clock ?? TimeProvider.System;
    readonly object gate = new();
    DateTime loadedMtime;
    DateTimeOffset checkedAt;
    Session? session;
    volatile bool present;
    volatile bool expired;

    public bool Configured => path is not null;

    /// <summary>The current session, or null when no usable cookies are configured. Checks the file at most every 2 s.</summary>
    public Session? Session
    {
        get
        {
            if (path is null) return null;
            lock (gate)
            {
                var now = time.GetUtcNow();
                if (now - checkedAt < TimeSpan.FromSeconds(2)) return session;
                checkedAt = now;
                try
                {
                    var mtime = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
                    if (mtime == loadedMtime) return session;
                    loadedMtime = mtime;
                    present = mtime != default;
                    session = mtime == default ? null : FromCookies(Netscape(ReadShared(path)));
                    expired = false; // a new file gets a fresh chance
                    if (present) Console.WriteLine(session is null ? $"  account: no youtube.com sign-in in {path}" : "  account: cookies loaded");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Being written right now: keep what we had and look again shortly.
                    loadedMtime = default;
                }
                return session;
            }
        }
    }

    /// <summary>Signed in: cookies are there and YouTube has not refused them.</summary>
    public bool SignedIn => !expired && Session is not null;

    /// <summary>
    /// "anonymous" (no cookies file), "signedIn", or "expired" (the file is there but has no youtube.com
    /// sign-in, or YouTube refused it).
    /// </summary>
    public string State => Session is null ? (present ? "expired" : "anonymous") : expired ? "expired" : "signedIn";

    public void MarkExpired()
    {
        if (!expired) Console.WriteLine("  account: YouTube refused the cookies (signed out). Refresh the cookies file.");
        expired = true;
    }

    public void MarkOk() => expired = false;

    /// <summary>The cookies file for yt-dlp (in-process resolver), or null when not signed in.</summary>
    public string? CookiesFile => SignedIn ? path : null;

    static string ReadShared(string p)
    {
        using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }

    /// <summary>Cookies (name, value) for youtube.com from a Netscape cookies.txt. Other domains are skipped.</summary>
    internal static List<(string Name, string Value)> Netscape(string text)
    {
        var list = new List<(string, string)>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            // "#HttpOnly_" prefixes a normal line; other # lines are comments.
            if (line.StartsWith("#HttpOnly_", StringComparison.Ordinal)) line = line["#HttpOnly_".Length..];
            else if (line.Length == 0 || line[0] == '#') continue;
            var f = line.Split('\t');
            if (f.Length < 7) continue;
            var domain = f[0].TrimStart('.').ToLowerInvariant();
            if (domain != "youtube.com" && !domain.EndsWith(".youtube.com", StringComparison.Ordinal)) continue;
            var name = f[5].Trim();
            var value = f[6].Trim();
            if (name.Length == 0 || name.Any(c => c is ';' or '=' or ' ' or '\t') || value.Any(c => c is ';' or '\r' or '\n')) continue;
            list.RemoveAll(x => x.Item1 == name); // the later line wins
            list.Add((name, value));
        }
        return list;
    }

    /// <summary>A session from parsed cookies, or null without a SAPISID (or __Secure-3PAPISID) cookie.</summary>
    internal static Session? FromCookies(List<(string Name, string Value)> cookies)
    {
        string? Find(string n) => cookies.FirstOrDefault(c => c.Name == n).Value;
        var sapisid = Find("SAPISID") ?? Find("__Secure-3PAPISID") ?? Find("__Secure-1PAPISID");
        if (string.IsNullOrEmpty(sapisid)) return null;
        return new Session(string.Join("; ", cookies.Select(c => c.Name + "=" + c.Value)), sapisid);
    }

    /// <summary>The Authorization header value: SAPISIDHASH {ts}_{sha1(ts + " " + SAPISID + " " + origin)}.</summary>
    public static string SapisidHash(long unixSeconds, string sapisid, string origin = Origin)
    {
        var ts = unixSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(ts + " " + sapisid + " " + origin));
        return "SAPISIDHASH " + ts + "_" + Convert.ToHexStringLower(hash);
    }

    public string Authorization(Session s) => SapisidHash(time.GetUtcNow().ToUnixTimeSeconds(), s.Sapisid);
}
