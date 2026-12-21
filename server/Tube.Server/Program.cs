using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.FileProviders;
using Transit;
using Tube.Server;

// The PIN gate's CLI (--transit-set-pin ...) runs before anything else and exits.
if (TransitAuth.RunCli(args)) return;

var builder = WebApplication.CreateSlimBuilder(args);
var opts = Options.From(builder.Configuration);

// "*" listens on IPv6 and IPv4 together (IPv4 only where IPv6 is off, e.g. some containers).
// IPv4-only made every "localhost" caller on Windows wait ~2 s for the IPv6 attempt to fail.
builder.WebHost.UseUrls($"http://*:{opts.Port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, TubeJson.Default));
builder.Services.AddCors();
// PIN gate (transit-ui 0.5.0): off until TRANSIT_SECRET is set, and not required while there is no user.
builder.Services.AddTransitAuth(o => o.AppName = "Tube");
builder.Services.AddSingleton(_ => new RemoteLog());
builder.Services.AddSingleton(opts);
builder.Services.AddSingleton(_ => new Music(
    new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.GZip, PooledConnectionLifetime = TimeSpan.FromMinutes(10), UseCookies = false })
    { Timeout = TimeSpan.FromSeconds(15) }, opts));
// Google sign-in (device flow) and the YouTube Data API share one client. Factories, so tests can swap them.
var google = new Lazy<HttpClient>(() => new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(10), UseCookies = false })
{ Timeout = TimeSpan.FromSeconds(15) });
builder.Services.AddSingleton(_ => new GoogleAuth(opts.GoogleClientId, opts.GoogleClientSecret, opts.DataDir, google.Value));
builder.Services.AddSingleton(sp => new YouTubeData(google.Value, sp.GetRequiredService<GoogleAuth>()));
// Saved albums: YouTube Music's internal API as YouTube's TV client (the only client that takes OAuth tokens now).
builder.Services.AddSingleton(sp => new AlbumLibrary(google.Value, sp.GetRequiredService<GoogleAuth>(), sp.GetRequiredService<Music>(), sp.GetRequiredService<Options>()));
if (opts.ResolverUrl is not null) builder.Services.AddSingleton(new RemoteResolver(opts.ResolverUrl, opts.ResolverToken));
builder.Services.AddSingleton(sp => new RecentStore(sp.GetRequiredService<Options>().DataDir));
builder.Services.AddSingleton(new Images(new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) })
{ Timeout = TimeSpan.FromSeconds(15) }));

var app = builder.Build();

var webFound = Directory.Exists(opts.WebDir);
Console.WriteLine($"Tube server {Options.Version} on port {opts.Port}");
Console.WriteLine($"  web client: {(webFound ? opts.WebDir : "not found (API only)")}");
var auth = app.Services.GetRequiredService<GoogleAuth>();
if (opts.LegacyCookies)
    Console.WriteLine("  account: the cookies.txt login was replaced by Google sign-in; TUBE_COOKIES / TUBE_RESOLVER_ACCOUNT_TOKEN are ignored");
if (!auth.LoginAvailable) Console.WriteLine("  account: Google sign-in off (set TUBE_GOOGLE_CLIENT_ID and TUBE_GOOGLE_CLIENT_SECRET)");
else Console.WriteLine($"  account: Google sign-in on, {auth.State}{(auth.Name is { } n ? " as " + n : "")} (token in {Path.Combine(opts.DataDir, "google.json")})");
if (opts.ResolverUrl is not null) Console.WriteLine($"  audio: yt-resolver at {opts.ResolverUrl}");
else Console.WriteLine($"  WARNING: {Resolver.NotConfigured}. Browsing works, playback will not.");

// The TV app runs from file:// and the Windows app from a local origin, so any origin may call.
// POSTs (account changes) are also checked by Post.Refused below.
app.UseCors(p => p.AllowAnyOrigin().WithMethods("GET", "HEAD", "POST", "OPTIONS").WithTransitHeaders()
    .WithExposedHeaders("Content-Range", "Content-Length", "Accept-Ranges", "X-Tube-Account"));

// The gate protects /api. Open (TransitAuth defaults, kept as is): /tv (the TV update bundle, no secrets),
// /api/log (TV diagnostics, rate limited, tt= and the device key are redacted client-side), /healthz and the
// sign-in calls /api/auth/{state,users,login}. Google's device flow needs no public callback: the server polls
// Google itself, so nothing else has to stay open. /api/stream and /api/img accept ?tt= (media token) for the TV.
app.UseTransitAuth();

// Every API answer says when the account's sign-in expired, so the client can tell the user once.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api") && ctx.RequestServices.GetRequiredService<GoogleAuth>().State == "expired")
        ctx.Response.Headers["X-Tube-Account"] = "expired";
    await next();
});

if (webFound)
{
    var files = new PhysicalFileProvider(opts.WebDir);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = files,
        OnPrepareResponse = ctx =>
        {
            var h = ctx.Context.Response.Headers;
            if (ctx.Context.Request.Path.StartsWithSegments("/assets")) h.CacheControl = "public, max-age=31536000, immutable";
            else h.CacheControl = "no-cache";
            // /tv/: the TV app's update bundle (manifest.json, app.js, app.css). Not hashed names, so
            // always revalidated (above); the TV fetches it from file:// (CORS *).
            if (ctx.Context.Request.Path.StartsWithSegments("/tv")) h.AccessControlAllowOrigin = "*";
        },
    });
}

var api = app.MapGroup("/api");
// TV diagnostics from the Samsung app (RemoteLog.cs); open on the LAN like the rest of the API.
api.MapRemoteLog();
app.MapTransitAuth();

static IResult Bad(string why) => Results.Json(new ErrorResponse(why), TubeJson.Default.ErrorResponse, statusCode: 400);
static IResult NoResolver() => Results.Json(new ErrorResponse(Resolver.NotConfigured), TubeJson.Default.ErrorResponse, statusCode: 503);
static IResult Upstream(string why) => Results.Json(new ErrorResponse(why), TubeJson.Default.ErrorResponse, statusCode: 502);

// Every handler goes through here, so a YouTube hiccup becomes a clean 502, never a crash page.
static async Task<IResult> Guard(Func<Task<IResult>> f)
{
    try { return await f(); }
    catch (UpstreamException e) when (e.Message == "not found") { return Results.Json(new ErrorResponse("not found"), TubeJson.Default.ErrorResponse, statusCode: 404); }
    catch (UpstreamException e) { return Upstream(e.Message); }
    catch (AccountException e) { return Results.Json(new ErrorResponse(e.Message), TubeJson.Default.ErrorResponse, statusCode: 401); }
    catch (QuotaException e) { return Results.Json(new ErrorResponse(e.Message), TubeJson.Default.ErrorResponse, statusCode: 503); }
    catch (GoogleException e) { return Upstream(e.Message); }
    catch (ResolveException e) { return Upstream(e.Message); }
    catch (HttpRequestException e) { return Upstream("YouTube unreachable: " + e.Message); }
    catch (TaskCanceledException) { return Upstream("YouTube timed out"); }
}

api.MapGet("/info", async Task<IResult> (HttpContext ctx, GoogleAuth g) =>
{
    var remote = ctx.RequestServices.GetService<RemoteResolver>();
    var extractor = remote is not null && await remote.Extractor(ctx.RequestAborted);
    return Results.Json(new InfoResponse("tube", Options.Version, extractor, g.State, g.Name, g.LoginAvailable), TubeJson.Default.InfoResponse);
});

// Home: without Google sign-in configured, the anonymous YouTube Music feed. With it configured,
// the account's own music when signed in, and nothing otherwise (the client shows a sign-in prompt).
api.MapGet("/home", (HttpContext ctx, Music m, YouTubeData yt, RecentStore recent, AlbumLibrary albums) => Guard(async () =>
{
    if (!yt.Auth.LoginAvailable) return Results.Json(await m.Home(), TubeJson.Default.HomeResult);
    if (!yt.Auth.SignedIn) return Results.Json(new HomeResult([]), TubeJson.Default.HomeResult);
    // Recently played = Tube's own recent plays (the Data API has no history). The device key (TV, Windows app)
    // sees everybody's, like the Smart Hub tiles; a PIN user only their own.
    var user = TransitAuth.CurrentUser(ctx);
    var played = recent.List(user == "device" ? null : RecentStore.Bucket(user)).Select(RecentStore.ToCard).ToArray();
    return Results.Json(await yt.Home(played, albums.Albums()), TubeJson.Default.HomeResult);
}));

api.MapGet("/search", (Music m, string? q) => Guard(async () =>
{
    q = q?.Trim();
    if (string.IsNullOrEmpty(q) || q.Length > 200) return Bad("q must be 1-200 characters");
    return Results.Json(await m.Search(q), TubeJson.Default.SearchResult);
}));

api.MapGet("/album/{id}", (Music m, string id) => Guard(async () =>
{
    if (!Ids.Browse(id) || !id.StartsWith("MPREb", StringComparison.Ordinal)) return Bad("invalid album id");
    return Results.Json(await m.Collection(id), TubeJson.Default.Collection);
}));

// Playlists open anonymously (Innertube). Signed in, LM / LL are the liked music, and a playlist the
// anonymous call cannot see (private, or empty) is loaded through the Data API.
api.MapGet("/playlist/{id}", (Music m, YouTubeData yt, string id) => Guard(async () =>
{
    if (!Ids.Browse(id)) return Bad("invalid playlist id");
    var bare = YouTubeData.Bare(id);
    var browseId = "VL" + bare;
    var signedIn = yt.Auth.SignedIn;
    if (signedIn && bare is "LM" or "LL") return Results.Json(await yt.LikedCollection(browseId), TubeJson.Default.Collection);
    Collection? anon = null;
    try { anon = await m.Collection(browseId); }
    catch (Exception e) when (signedIn && e is UpstreamException or HttpRequestException or TaskCanceledException) { }
    if (signedIn && (anon is null || anon.Tracks.Length == 0))
    {
        try { return Results.Json(await yt.Playlist(bare), TubeJson.Default.Collection); }
        catch (UpstreamException) when (anon is not null) { /* keep the anonymous page */ }
    }
    return Results.Json(anon!, TubeJson.Default.Collection);
}));

api.MapGet("/artist/{id}", (Music m, string id) => Guard(async () =>
{
    if (!Ids.Browse(id)) return Bad("invalid artist id");
    return Results.Json(await m.Artist(id), TubeJson.Default.ArtistPage);
}));

api.MapGet("/track/{id}", (Music m, string id) => Guard(async () =>
{
    if (!Ids.Video(id)) return Bad("invalid id");
    return Results.Json(await m.TrackInfo(id), TubeJson.Default.TrackInfo);
}));

api.MapGet("/lyrics/{id}", (Music m, string id) => Guard(async () =>
{
    if (!Ids.Video(id)) return Bad("invalid id");
    var l = await m.Lyrics(id);
    return l is null
        ? Results.Json(new ErrorResponse("no lyrics"), TubeJson.Default.ErrorResponse, statusCode: 404)
        : Results.Json(l, TubeJson.Default.Lyrics);
}));

api.MapGet("/radio", (Music m, string? id, string? list, string? cont) => Guard(async () =>
{
    if (id is null && list is null) return Bad("id or list is required");
    if (id is not null && !Ids.Video(id)) return Bad("invalid id");
    if (list is not null && !Ids.Browse(list)) return Bad("invalid list");
    if (cont is not null && !Ids.Continuation(cont)) return Bad("invalid cont");
    return Results.Json(await m.Radio(id, list, cont), TubeJson.Default.RadioResult);
}));

api.MapGet("/img", (HttpContext ctx, Images images, string? u) => Guard(async () =>
{
    if (u is null || u.Length > 2048 || !Images.Allowed(u, out var uri)) return Bad("invalid image url");
    var img = await images.Get(uri);
    ctx.Response.Headers.CacheControl = "public, max-age=604800, immutable";
    return Results.Bytes(img.Bytes, img.ContentType);
}));

// Resolves a track ahead of time (the next one in the queue), so pressing play is instant.
api.MapGet("/prepare/{id}", (HttpContext ctx, string id, string? q) =>
{
    if (!Ids.Video(id)) return Bad("invalid id");
    if (ctx.RequestServices.GetService<RemoteResolver>() is not { } remote) return NoResolver();
    remote.Prepare(id, q == "low");
    return Results.NoContent();
});

api.MapMethods("/stream/{id}", ["GET", "HEAD"], async (HttpContext ctx, string id, string? q) =>
{
    if (!Ids.Video(id)) { await Bad("invalid id").ExecuteAsync(ctx); return; }
    var low = q == "low"; // low consumption: smaller audio stream
    if (ctx.RequestServices.GetService<RemoteResolver>() is not { } remote) { await NoResolver().ExecuteAsync(ctx); return; }
    try
    {
        await remote.Proxy(ctx, id, low);
    }
    catch (ResolveException e) when (!ctx.Response.HasStarted) { await Upstream(e.Message).ExecuteAsync(ctx); }
    catch (HttpRequestException e) when (!ctx.Response.HasStarted) { await Upstream("audio unreachable: " + e.Message).ExecuteAsync(ctx); }
    catch (Exception) when (ctx.RequestAborted.IsCancellationRequested) { /* the player moved on */ }
});

// ---- account (Google sign-in + YouTube Data API; 401 when not signed in) ------------------------

api.MapGet("/account", (GoogleAuth g) => Results.Json(g.Info(), TubeJson.Default.AccountInfo));

api.MapPost("/account/login", (HttpContext ctx, GoogleAuth g) => Guard(async () =>
{
    if (Post.Refused(ctx) is { } refused) return refused;
    if (!g.LoginAvailable)
        return Results.Json(new ErrorResponse("Google sign-in is not configured (TUBE_GOOGLE_CLIENT_ID / TUBE_GOOGLE_CLIENT_SECRET)"), TubeJson.Default.ErrorResponse, statusCode: 503);
    return Results.Json(await g.Login(ctx.RequestAborted), TubeJson.Default.AccountInfo);
}));

api.MapPost("/account/logout", (HttpContext ctx, GoogleAuth g) => Guard(async () =>
{
    if (Post.Refused(ctx) is { } refused) return refused;
    return Results.Json(await g.Logout(CancellationToken.None), TubeJson.Default.AccountInfo);
}));

api.MapGet("/library", (YouTubeData yt, AlbumLibrary albums) => Guard(async () =>
{
    var saved = YouTubeData.Section(albums.Albums());
    var lib = await yt.Library();
    return Results.Json(lib with { Albums = await saved }, TubeJson.Default.LibraryResult);
}));

// Liked / in-a-playlist marks for song rows: ?ids=a,b,c (at most 200). Empty when not signed in.
api.MapGet("/marks", (YouTubeData yt, string? ids) => Guard(async () =>
{
    var list = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();
    if (list.Length > YouTubeData.MaxMarkQuery || list.Any(id => !Ids.Video(id))) return Bad("ids must be up to 200 video ids");
    if (!yt.Auth.SignedIn || list.Length == 0) return Results.Json(new MarksResult([], []), TubeJson.Default.MarksResult);
    return Results.Json(await yt.Marks(list), TubeJson.Default.MarksResult);
}));

// The account's liked songs by an artist (artist page). Empty when not signed in.
api.MapGet("/artist/{id}/liked", (Music m, YouTubeData yt, string id) => Guard(async () =>
{
    if (!Ids.Browse(id)) return Bad("invalid artist id");
    if (!yt.Auth.SignedIn) return Results.Json(new TrackListResult([]), TubeJson.Default.TrackListResult);
    var page = await m.Artist(id);
    return Results.Json(new TrackListResult(await yt.LikedBy(id, page.Name)), TubeJson.Default.TrackListResult);
}));

// Saved albums (YouTube Music library). 401 when not signed in; 502 when YouTube refuses the TV client.
api.MapGet("/album/{id}/saved", (AlbumLibrary albums, string id) => Guard(async () =>
{
    if (!Ids.Browse(id) || !id.StartsWith("MPREb", StringComparison.Ordinal)) return Bad("invalid album id");
    return Results.Json(new SavedBody(await albums.IsSaved(id)), TubeJson.Default.SavedBody);
}));

api.MapPost("/album/{id}/save", (HttpContext ctx, AlbumLibrary albums, string id) => Guard(async () =>
{
    if (!Ids.Browse(id) || !id.StartsWith("MPREb", StringComparison.Ordinal)) return Bad("invalid album id");
    if (Post.Refused(ctx) is { } refused) return refused;
    var body = await Post.Read(ctx, TubeJson.Default.SavedBody);
    if (body?.Saved is not { } save) return Bad("saved (true or false) is required");
    await albums.Save(id, save);
    return Results.Json(new SavedBody(save), TubeJson.Default.SavedBody);
}));

api.MapGet("/like/{id}", (YouTubeData yt, string id) => Guard(async () =>
{
    if (!Ids.Video(id)) return Bad("invalid id");
    return Results.Json(new RatingBody(await yt.Rating(id)), TubeJson.Default.RatingBody);
}));

api.MapPost("/like/{id}", (HttpContext ctx, YouTubeData yt, string id) => Guard(async () =>
{
    if (!Ids.Video(id)) return Bad("invalid id");
    if (Post.Refused(ctx) is { } refused) return refused;
    var body = await Post.Read(ctx, TubeJson.Default.RatingBody);
    if (body?.Rating is null || !YouTubeData.ValidRating(body.Rating)) return Bad("rating must be like, dislike or none");
    await yt.Rate(id, body.Rating);
    return Results.Json(body, TubeJson.Default.RatingBody);
}));

api.MapGet("/my-playlists", (YouTubeData yt, string? id) => Guard(async () =>
{
    if (id is null || !Ids.Video(id)) return Bad("id (the song to add) is required");
    return Results.Json(await yt.AddablePlaylists(id), TubeJson.Default.PlaylistOptions);
}));

api.MapPost("/playlist/{id}/add", (HttpContext ctx, Music m, YouTubeData yt, string id) => Guard(async () =>
{
    if (!Ids.Browse(id)) return Bad("invalid playlist id");
    if (Post.Refused(ctx) is { } refused) return refused;
    var body = await Post.Read(ctx, TubeJson.Default.AddBody);
    if (body?.VideoId is null || !Ids.Video(body.VideoId)) return Bad("videoId is required");
    await yt.AddToPlaylist(id, body.VideoId);
    m.Forget("VL" + YouTubeData.Bare(id));
    return Results.NoContent();
}));

api.MapPost("/playlists", (HttpContext ctx, YouTubeData yt) => Guard(async () =>
{
    if (Post.Refused(ctx) is { } refused) return refused;
    var body = await Post.Read(ctx, TubeJson.Default.CreateBody);
    var title = body?.Title?.Trim() ?? "";
    if (title.Length is 0 or > 150) return Bad("title must be 1-150 characters");
    if (body!.VideoId is not null && !Ids.Video(body.VideoId)) return Bad("invalid videoId");
    return Results.Json(new CreatedPlaylist(await yt.CreatePlaylist(title, body.VideoId)), TubeJson.Default.CreatedPlaylist);
}));

// ---- recently played + Samsung Smart Hub Preview -------------------------------------------------

// The clients report when playback of a track or collection starts: one entry per kind + id, newest first, 30 at most.
// Per transit user when one is signed in, else one shared list (the TV's device key counts as shared).
api.MapPost("/recent", async Task<IResult> (HttpContext ctx, RecentStore recent) =>
{
    if (Post.Refused(ctx) is { } refused) return refused;
    var entry = RecentStore.Clean(await Post.Read(ctx, TubeJson.Default.RecentBody), 0);
    if (entry is null) return Bad("kind (track, album, playlist or artist), id and title are required");
    recent.Add(RecentStore.Bucket(TransitAuth.CurrentUser(ctx)), entry);
    return Results.NoContent();
});

// The TV's Smart Hub tiles (the .wgt's config.xml points here: TRANSIT_PREVIEW_URL). Gated like /api with ?k= (TransitAuth).
app.MapTransitPreview(async ctx =>
{
    try { return await Preview.Build(ctx, ctx.RequestServices.GetRequiredService<RecentStore>(), ctx.RequestServices.GetRequiredService<YouTubeData>()); }
    catch (Exception e) when (e is not OperationCanceledException) { return TransitPreview.Empty(DateTimeOffset.UtcNow); }
});

// The tile art at Samsung's size (Images.Allowed hosts only), under /tv/preview/ so ?k= passes the gate.
app.MapGet("/tv/preview/img", (HttpContext ctx, Images images, string? u) => Guard(async () =>
{
    if (u is null || u.Length > 2048 || !Images.Allowed(u, out var uri)) return Bad("invalid image url");
    var img = await images.Get(uri);
    ctx.Response.Headers.CacheControl = "public, max-age=86400";
    return Results.Bytes(img.Bytes, img.ContentType);
}));

app.MapFallback("/api/{**rest}", () => Results.Json(new ErrorResponse("not found"), TubeJson.Default.ErrorResponse, statusCode: 404));

var index = Path.Combine(opts.WebDir, "index.html");
app.MapFallback((HttpContext http) =>
{
    if (!HttpMethods.IsGet(http.Request.Method) || http.Request.Path.StartsWithSegments("/tv")) return Results.NotFound();
    if (!File.Exists(index)) return Results.Text("Tube server is running. No web client was found (TUBE_WEB).\n");
    http.Response.Headers.CacheControl = "no-cache";
    return Results.File(index, "text/html");
});

app.Run();

public partial class Program;

/// <summary>Checks for the POST routes, which change the account (sign-in, ratings, playlists).</summary>
static class Post
{
    /// <summary>
    /// Refuses what a web page elsewhere could send (CSRF): the body must be JSON (so a browser has
    /// to ask first), and a browser Origin must be this server, a local dev server, or "null" (the
    /// TV app runs from file://).
    /// </summary>
    public static IResult? Refused(HttpContext ctx)
    {
        var type = ctx.Request.ContentType ?? "";
        if (!type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
            return Results.Json(new ErrorResponse("send application/json"), TubeJson.Default.ErrorResponse, statusCode: 415);
        return Allowed(ctx.Request.Headers.Origin.ToString(), ctx.Request.Scheme + "://" + ctx.Request.Host.Value) ? null
            : Results.Json(new ErrorResponse("origin not allowed"), TubeJson.Default.ErrorResponse, statusCode: 403);
    }

    internal static bool Allowed(string origin, string self) =>
        origin.Length == 0 || origin == "null" || string.Equals(origin, self, StringComparison.OrdinalIgnoreCase)
        || origin.StartsWith("http://localhost:", StringComparison.OrdinalIgnoreCase) || origin.StartsWith("http://127.0.0.1:", StringComparison.Ordinal);

    public static async Task<T?> Read<T>(HttpContext ctx, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        try { return await System.Text.Json.JsonSerializer.DeserializeAsync(ctx.Request.Body, type, ctx.RequestAborted); }
        catch (System.Text.Json.JsonException) { return null; }
    }
}

static partial class Ids
{
    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")] private static partial Regex VideoRe();
    [GeneratedRegex("^[A-Za-z0-9_-]{2,128}$")] private static partial Regex BrowseRe();
    [GeneratedRegex("^[A-Za-z0-9_%=-]{1,4096}$")] private static partial Regex ContRe();

    public static bool Video(string s) => VideoRe().IsMatch(s);
    public static bool Browse(string s) => BrowseRe().IsMatch(s);
    public static bool Continuation(string s) => ContRe().IsMatch(s);
}
