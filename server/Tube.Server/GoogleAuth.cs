using System.Net.Http.Headers;
using System.Text.Json;

namespace Tube.Server;

/// <summary>Google answered something we cannot use (a refused client, quota, an unreadable reply).</summary>
public sealed class GoogleException(string message) : Exception(message);

/// <summary>
/// The optional Google account: OAuth 2.0 device flow ("TVs and Limited Input devices" client) for the
/// YouTube Data API. The refresh token (and the channel name) live in TUBE_DATA/google.json; the access
/// token only in memory. Never log tokens, device codes or the client secret.
/// </summary>
public sealed class GoogleAuth
{
    public const string Scope = "https://www.googleapis.com/auth/youtube";
    const string DeviceUrl = "https://oauth2.googleapis.com/device/code";
    const string TokenUrl = "https://oauth2.googleapis.com/token";
    const string RevokeUrl = "https://oauth2.googleapis.com/revoke";
    const string ChannelsUrl = "https://www.googleapis.com/youtube/v3/channels?part=snippet&mine=true";

    readonly string? clientId;
    readonly string? clientSecret;
    readonly string file;
    readonly HttpClient http;
    readonly TimeProvider time;
    readonly TextWriter? log;
    readonly Func<TimeSpan, CancellationToken, Task> delay;

    readonly object gate = new();
    readonly SemaphoreSlim refreshGate = new(1, 1);
    GoogleToken? stored;
    Pending? pending;
    string? lastError;
    string? access;
    DateTimeOffset accessExpires;
    int generation;

    sealed record Pending(string UserCode, string VerificationUrl, DateTimeOffset ExpiresAt, CancellationTokenSource Cts);

    /// <param name="delay">Waits between polls (tests replace it); defaults to Task.Delay on <paramref name="clock"/>.</param>
    /// <param name="log">Where status lines go (default Console.Out). Nothing secret is ever written.</param>
    public GoogleAuth(string? clientId, string? clientSecret, string dataDir, HttpClient? http = null, TimeProvider? clock = null,
        TextWriter? log = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        this.clientId = clientId;
        this.clientSecret = clientSecret;
        file = Path.Combine(dataDir, "google.json");
        this.http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        time = clock ?? TimeProvider.System;
        this.log = log;
        this.delay = delay ?? ((d, ct) => Task.Delay(d, time, ct));
        stored = Load();
    }

    public bool LoginAvailable => clientId is not null && clientSecret is not null;

    /// <summary>Changes on every sign-in and sign-out, so caches of the old account are never served.</summary>
    public int Generation => Volatile.Read(ref generation);

    /// <summary>A usable refresh token is stored (a pending new sign-in does not change that).</summary>
    public bool SignedIn
    {
        get { lock (gate) return LoginAvailable && stored is { Expired: false }; }
    }

    /// <summary>"pending" while a sign-in waits for the user, else "signedIn", "expired" or "anonymous".</summary>
    public string State
    {
        get
        {
            lock (gate)
            {
                if (pending is not null) return "pending";
                if (!LoginAvailable || stored is null) return "anonymous";
                return stored.Expired ? "expired" : "signedIn";
            }
        }
    }

    /// <summary>Google refused the stored refresh token: reported until the user signs in again or out.</summary>
    public bool Expired
    {
        get { lock (gate) return LoginAvailable && stored is { Expired: true }; }
    }

    public string? Name
    {
        get { lock (gate) return LoginAvailable && stored?.Name is { Length: > 0 } n ? n : null; }
    }

    /// <summary>The GET /api/account answer.</summary>
    public AccountInfo Info()
    {
        lock (gate)
        {
            var p = pending;
            return new AccountInfo(State, Name, p?.UserCode, p?.VerificationUrl, p?.ExpiresAt.ToUnixTimeSeconds(), lastError, LoginAvailable);
        }
    }

    void Log(string line) => (log ?? Console.Out).WriteLine("  account: " + line);

    // ---- storage -----------------------------------------------------------------------------------

    GoogleToken? Load()
    {
        try
        {
            if (!File.Exists(file)) return null;
            var t = JsonSerializer.Deserialize(File.ReadAllText(file), TubeJson.Default.GoogleToken);
            return t is { RefreshToken.Length: > 0 } ? t : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Log($"could not read {file} ({e.GetType().Name}); signed out");
            return null;
        }
    }

    void Save(GoogleToken t)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(t, TubeJson.Default.GoogleToken));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Still signed in until the server restarts.
            Log($"could not write {file} ({e.GetType().Name}); the sign-in will not survive a restart (TUBE_DATA must be writable)");
        }
    }

    // ---- device flow -------------------------------------------------------------------------------

    /// <summary>
    /// Starts a device-flow sign-in (cancelling one that is still waiting) and polls in the background.
    /// Returns the pending state with the code to show.
    /// </summary>
    public async Task<AccountInfo> Login(CancellationToken ct = default)
    {
        if (!LoginAvailable) throw new InvalidOperationException("Google sign-in is not configured");
        lock (gate)
        {
            pending?.Cts.Cancel();
            pending = null;
            lastError = null;
        }

        using var doc = await PostForm(DeviceUrl, [new("client_id", clientId!), new("scope", Scope)], ct);
        var root = doc.RootElement;
        var error = root.At("error").Str();
        if (error.Length > 0) throw new GoogleException($"Google refused the sign-in request ({error})");
        var deviceCode = root.At("device_code").Str();
        var userCode = root.At("user_code").Str();
        var url = root.At("verification_url").Str();
        if (url.Length == 0) url = root.At("verification_uri").Str();
        if (deviceCode.Length == 0 || userCode.Length == 0 || url.Length == 0) throw new GoogleException("Google sent an unreadable sign-in code");
        var expiresIn = Int(root.At("expires_in"), 1800);
        var interval = Math.Max(1, Int(root.At("interval"), 5));

        var p = new Pending(userCode, url, time.GetUtcNow().AddSeconds(expiresIn), new CancellationTokenSource());
        lock (gate)
        {
            pending?.Cts.Cancel();
            pending = p;
        }
        Log("sign-in started, waiting for the code to be entered");
        _ = Poll(p, deviceCode, interval);
        return Info();
    }

    /// <summary>The background poll of one sign-in. Only touches state while it is still the current one.</summary>
    internal Task? Polling { get; private set; }

    Task Poll(Pending p, string deviceCode, int interval) => Polling = PollLoop(p, deviceCode, interval);

    async Task PollLoop(Pending p, string deviceCode, int interval)
    {
        var ct = p.Cts.Token;
        try
        {
            while (true)
            {
                await delay(TimeSpan.FromSeconds(interval), ct);
                ct.ThrowIfCancellationRequested();
                if (time.GetUtcNow() >= p.ExpiresAt) { Finish(p, "expired_token"); return; }

                JsonDocument doc;
                try
                {
                    doc = await PostForm(TokenUrl, [new("client_id", clientId!), new("client_secret", clientSecret!),
                        new("device_code", deviceCode), new("grant_type", "urn:ietf:params:oauth:grant-type:device_code")], ct);
                }
                catch (Exception e) when (e is HttpRequestException or GoogleException || e is TaskCanceledException && !ct.IsCancellationRequested)
                {
                    continue; // a network hiccup: try again at the next interval
                }

                using (doc)
                {
                    var root = doc.RootElement;
                    var error = root.At("error").Str();
                    switch (error)
                    {
                        case "authorization_pending": continue;
                        case "slow_down": interval += 5; continue;
                        case "": break;
                        default: Finish(p, error); return; // access_denied, expired_token, invalid_client, ...
                    }
                    var refresh = root.At("refresh_token").Str();
                    var token = root.At("access_token").Str();
                    if (refresh.Length == 0 || token.Length == 0) { Finish(p, "no_token"); return; }
                    var expires = time.GetUtcNow().AddSeconds(Int(root.At("expires_in"), 3600));
                    var name = await ChannelName(token, ct);
                    lock (gate)
                    {
                        if (pending != p) return; // replaced or signed out meanwhile
                        stored = new GoogleToken(refresh, name);
                        access = token;
                        accessExpires = expires;
                        pending = null;
                        lastError = null;
                        Interlocked.Increment(ref generation);
                        Save(stored);
                    }
                    Log(name is null ? "signed in to Google" : $"signed in to Google as {name}");
                    return;
                }
            }
        }
        catch (OperationCanceledException) { /* replaced by a new sign-in, or signed out */ }
        catch (Exception e)
        {
            Finish(p, "error");
            Log($"sign-in failed ({e.GetType().Name})");
        }
    }

    void Finish(Pending p, string error)
    {
        lock (gate)
        {
            if (pending != p) return;
            pending = null;
            lastError = error;
        }
        Log($"sign-in did not finish ({error})");
    }

    /// <summary>The signed-in channel's title (channels.list mine=true, 1 unit), or null.</summary>
    async Task<string?> ChannelName(string token, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, ChannelsUrl);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var res = await http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var name = doc.RootElement.At("items", 0, "snippet", "title").Str();
            return name.Length > 0 ? name : null;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is TaskCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    // ---- access token ------------------------------------------------------------------------------

    /// <summary>
    /// A valid access token, refreshed when less than 60 s are left. Pass the token the API just refused
    /// as <paramref name="rejected"/> to force a refresh (unless another caller already got a new one).
    /// Concurrent callers share one refresh. Throws <see cref="AccountException"/> when not signed in,
    /// or when Google refuses the refresh token (the account becomes "expired").
    /// </summary>
    public async Task<string> AccessToken(string? rejected = null, CancellationToken ct = default)
    {
        string? Usable()
        {
            lock (gate)
            {
                if (!LoginAvailable || stored is null || stored.Expired) throw new AccountException(stored is { Expired: true } && LoginAvailable ? "expired" : "anonymous");
                if (access is not null && access != rejected && accessExpires - time.GetUtcNow() > TimeSpan.FromSeconds(60)) return access;
                return null;
            }
        }

        if (Usable() is { } fast) return fast;
        await refreshGate.WaitAsync(ct);
        try
        {
            if (Usable() is { } shared) return shared; // another caller refreshed while we waited
            GoogleToken token;
            lock (gate) token = stored!;

            using var doc = await PostForm(TokenUrl, [new("client_id", clientId!), new("client_secret", clientSecret!),
                new("refresh_token", token.RefreshToken), new("grant_type", "refresh_token")], ct);
            var root = doc.RootElement;
            var error = root.At("error").Str();
            if (error == "invalid_grant")
            {
                MarkExpired();
                throw new AccountException("expired");
            }
            if (error.Length > 0) throw new GoogleException($"Google refused to refresh the sign-in ({error})");
            var fresh = root.At("access_token").Str();
            if (fresh.Length == 0) throw new GoogleException("Google sent no access token");
            lock (gate)
            {
                if (stored != token) throw new AccountException(State == "expired" ? "expired" : "anonymous"); // signed out meanwhile
                access = fresh;
                accessExpires = time.GetUtcNow().AddSeconds(Int(root.At("expires_in"), 3600));
            }
            return fresh;
        }
        finally { refreshGate.Release(); }
    }

    /// <summary>Google refused the sign-in: keep the file (marked) so the UI can say "sign in again".</summary>
    public void MarkExpired()
    {
        lock (gate)
        {
            if (stored is null || stored.Expired) return;
            stored = stored with { Expired = true };
            access = null;
            Save(stored);
        }
        Log("Google refused the sign-in (expired). Sign in again in Settings.");
    }

    /// <summary>Revokes the refresh token (best effort), deletes google.json and goes anonymous.</summary>
    public async Task<AccountInfo> Logout(CancellationToken ct = default)
    {
        GoogleToken? token;
        lock (gate)
        {
            pending?.Cts.Cancel();
            pending = null;
            lastError = null;
            token = stored;
            stored = null;
            access = null;
            Interlocked.Increment(ref generation);
            try { if (File.Exists(file)) File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log($"could not delete {file} ({e.GetType().Name})"); }
        }
        if (token is not null)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, RevokeUrl + "?token=" + Uri.EscapeDataString(token.RefreshToken))
                {
                    Content = new FormUrlEncodedContent([]),
                };
                using var res = await http.SendAsync(req, ct);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { /* best effort */ }
            Log("signed out of Google");
        }
        return Info();
    }

    // ---- helpers -----------------------------------------------------------------------------------

    /// <summary>A form POST to Google's OAuth endpoints. Error answers (400/401/403/428) carry JSON too.</summary>
    async Task<JsonDocument> PostForm(string url, KeyValuePair<string, string>[] fields, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields) };
        using var res = await http.SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        try
        {
            var doc = JsonDocument.Parse(body.Length == 0 ? "{}" : body);
            if (!res.IsSuccessStatusCode && doc.RootElement.At("error").ValueKind == JsonValueKind.Undefined)
            {
                doc.Dispose();
                throw new GoogleException($"Google answered {(int)res.StatusCode}");
            }
            return doc;
        }
        catch (JsonException) { throw new GoogleException($"Google answered {(int)res.StatusCode} with unreadable JSON"); }
    }

    static int Int(JsonElement e, int fallback) =>
        e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var v) && v > 0 ? v : fallback;
}
