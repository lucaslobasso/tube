using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.FileProviders;
using Tube.Server;

var builder = WebApplication.CreateSlimBuilder(args);
var opts = Options.From(builder.Configuration);

// "*" listens on IPv6 and IPv4 together (IPv4 only where IPv6 is off, e.g. some containers).
// IPv4-only made every "localhost" caller on Windows wait ~2 s for the IPv6 attempt to fail.
builder.WebHost.UseUrls($"http://*:{opts.Port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, TubeJson.Default));
builder.Services.AddCors();
builder.Services.AddSingleton(_ => new RemoteLog());
builder.Services.AddSingleton(opts);
var account = new Account(opts.Cookies);
builder.Services.AddSingleton(account);
builder.Services.AddSingleton(new Music(
    new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.GZip, PooledConnectionLifetime = TimeSpan.FromMinutes(10), UseCookies = false })
    { Timeout = TimeSpan.FromSeconds(15) }, opts, account));
if (opts.ResolverUrl is null) builder.Services.AddSingleton<IResolver>(new Resolver(opts, account));
else builder.Services.AddSingleton(new RemoteResolver(opts.ResolverUrl, opts.ResolverToken, opts.ResolverAccountToken, account));
builder.Services.AddSingleton(new Images(new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) })
{ Timeout = TimeSpan.FromSeconds(15) }));
builder.Services.AddSingleton(new MediaClient(new HttpClient(new SocketsHttpHandler
{
    AutomaticDecompression = DecompressionMethods.None,
    PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    ConnectTimeout = TimeSpan.FromSeconds(10),
})
{ Timeout = Timeout.InfiniteTimeSpan }));

var app = builder.Build();

var webFound = Directory.Exists(opts.WebDir);
Console.WriteLine($"Tube server {Options.Version} on port {opts.Port}");
Console.WriteLine($"  web client: {(webFound ? opts.WebDir : "not found (API only)")}");
// Checked in the background: a cold yt-dlp start can take seconds, and the server should answer at once.
string? ytdlpVersion = null;
if (opts.Cookies is not null)
{
    Console.WriteLine($"  account: cookies file {opts.Cookies} (re-read when it changes)");
    if (account.Session is null && account.State == "anonymous") Console.WriteLine("  account: no cookies file yet, anonymous");
}
if (opts.Cookies is not null && opts.ResolverUrl is not null && opts.ResolverAccountToken is null)
    Console.WriteLine("  account: TUBE_RESOLVER_ACCOUNT_TOKEN is unset, so audio from yt-resolver stays anonymous");
if (opts.ResolverUrl is not null) Console.WriteLine($"  audio: yt-resolver at {opts.ResolverUrl}");
else _ = Resolver.Version(opts.YtDlp).ContinueWith(t =>
{
    ytdlpVersion = t.Result;
    Console.WriteLine(ytdlpVersion is null
        ? $"  WARNING: yt-dlp not found (\"{opts.YtDlp}\"). Browsing works, playback will not. Install yt-dlp or set TUBE_YTDLP."
        : $"  yt-dlp {ytdlpVersion}");
}, TaskScheduler.Default);

// The TV app runs from file:// and the Windows app from a local origin, so any origin may call.
// POSTs (account changes) are also checked by Post.Refused below.
app.UseCors(p => p.AllowAnyOrigin().WithMethods("GET", "HEAD", "POST", "OPTIONS").WithHeaders("Range", "Content-Type")
    .WithExposedHeaders("Content-Range", "Content-Length", "Accept-Ranges", "X-Tube-Account"));

// Every API answer says when the account's sign-in expired, so the client can tell the user once.
app.Use(async (ctx, next) =>
{
    if (account.Configured && ctx.Request.Path.StartsWithSegments("/api") && account.State == "expired")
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

static IResult Bad(string why) => Results.Json(new ErrorResponse(why), TubeJson.Default.ErrorResponse, statusCode: 400);
static IResult Upstream(string why) => Results.Json(new ErrorResponse(why), TubeJson.Default.ErrorResponse, statusCode: 502);

// Every handler goes through here, so a YouTube hiccup becomes a clean 502, never a crash page.
static async Task<IResult> Guard(Func<Task<IResult>> f)
{
    try { return await f(); }
    catch (UpstreamException e) when (e.Message == "not found") { return Results.Json(new ErrorResponse("not found"), TubeJson.Default.ErrorResponse, statusCode: 404); }
    catch (UpstreamException e) { return Upstream(e.Message); }
    catch (AccountException e) { return Results.Json(new ErrorResponse(e.Message), TubeJson.Default.ErrorResponse, statusCode: 401); }
    catch (ResolveException e) { return Upstream(e.Message); }
    catch (HttpRequestException e) { return Upstream("YouTube unreachable: " + e.Message); }
    catch (TaskCanceledException) { return Upstream("YouTube timed out"); }
}

api.MapGet("/info", async Task<IResult> (HttpContext ctx) =>
{
    var remote = ctx.RequestServices.GetService<RemoteResolver>();
    var extractor = remote is not null ? await remote.Extractor(ctx.RequestAborted) : ytdlpVersion is not null;
    var name = await ctx.RequestServices.GetRequiredService<Music>().AccountName();
    return Results.Json(new InfoResponse("tube", Options.Version, extractor, account.State, name), TubeJson.Default.InfoResponse);
});

api.MapGet("/home", (Music m) => Guard(async () => Results.Json(await m.Home(), TubeJson.Default.HomeResult)));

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

api.MapGet("/playlist/{id}", (Music m, string id) => Guard(async () =>
{
    if (!Ids.Browse(id)) return Bad("invalid playlist id");
    var browseId = id.StartsWith("VL", StringComparison.Ordinal) ? id : "VL" + id;
    return Results.Json(await m.Collection(browseId), TubeJson.Default.Collection);
}));

api.MapGet("/artist/{id}", (Music m, string id) => Guard(async () =>
{
    if (!Ids.Browse(id)) return Bad("invalid artist id");
    return Results.Json(await m.Artist(id), TubeJson.Default.ArtistPage);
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
    var low = q == "low";
    if (ctx.RequestServices.GetService<RemoteResolver>() is { } remote)
    {
        remote.Prepare(id, low);
        return Results.NoContent();
    }
    _ = ctx.RequestServices.GetRequiredService<IResolver>().Resolve(id, low).ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
    return Results.NoContent();
});

api.MapMethods("/stream/{id}", ["GET", "HEAD"], async (HttpContext ctx, MediaClient media, string id, string? q) =>
{
    if (!Ids.Video(id)) { await Bad("invalid id").ExecuteAsync(ctx); return; }
    var low = q == "low"; // low consumption: smaller audio stream
    try
    {
        if (ctx.RequestServices.GetService<RemoteResolver>() is { } remote) await remote.Proxy(ctx, id, low);
        else await media.Proxy(ctx, ctx.RequestServices.GetRequiredService<IResolver>(), id, low);
    }
    catch (ResolveException e) when (!ctx.Response.HasStarted) { await Upstream(e.Message).ExecuteAsync(ctx); }
    catch (HttpRequestException e) when (!ctx.Response.HasStarted) { await Upstream("audio unreachable: " + e.Message).ExecuteAsync(ctx); }
    catch (Exception) when (ctx.RequestAborted.IsCancellationRequested) { /* the player moved on */ }
});

// ---- account (signed in with TUBE_COOKIES; 401 when not) ---------------------------------------

api.MapGet("/library", (Music m) => Guard(async () => Results.Json(await m.Library(), TubeJson.Default.LibraryResult)));

api.MapGet("/like/{id}", (Music m, string id) => Guard(async () =>
{
    if (!Ids.Video(id)) return Bad("invalid id");
    return Results.Json(new RatingBody(await m.LikeStatus(id)), TubeJson.Default.RatingBody);
}));

api.MapPost("/like/{id}", (HttpContext ctx, Music m, string id) => Guard(async () =>
{
    if (!Ids.Video(id)) return Bad("invalid id");
    if (Post.Refused(ctx) is { } refused) return refused;
    var body = await Post.Read(ctx, TubeJson.Default.RatingBody);
    if (body?.Rating is null || Music.RateEndpoint(body.Rating) is null) return Bad("rating must be like, dislike or none");
    await m.Rate(id, body.Rating);
    return Results.Json(body, TubeJson.Default.RatingBody);
}));

api.MapGet("/my-playlists", (Music m, string? id) => Guard(async () =>
{
    if (id is null || !Ids.Video(id)) return Bad("id (the song to add) is required");
    return Results.Json(await m.AddablePlaylists(id), TubeJson.Default.PlaylistOptions);
}));

api.MapPost("/playlist/{id}/add", (HttpContext ctx, Music m, string id) => Guard(async () =>
{
    if (!Ids.Browse(id)) return Bad("invalid playlist id");
    if (Post.Refused(ctx) is { } refused) return refused;
    var body = await Post.Read(ctx, TubeJson.Default.AddBody);
    if (body?.VideoId is null || !Ids.Video(body.VideoId)) return Bad("videoId is required");
    await m.AddToPlaylist(id, body.VideoId);
    return Results.NoContent();
}));

api.MapPost("/playlists", (HttpContext ctx, Music m) => Guard(async () =>
{
    if (Post.Refused(ctx) is { } refused) return refused;
    var body = await Post.Read(ctx, TubeJson.Default.CreateBody);
    var title = body?.Title?.Trim() ?? "";
    if (title.Length is 0 or > 150) return Bad("title must be 1-150 characters");
    if (body!.VideoId is not null && !Ids.Video(body.VideoId)) return Bad("invalid videoId");
    return Results.Json(new CreatedPlaylist(await m.CreatePlaylist(title, body.VideoId)), TubeJson.Default.CreatedPlaylist);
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

/// <summary>Checks for the POST routes, which change the YouTube account.</summary>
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
