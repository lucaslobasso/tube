using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.FileProviders;
using Station.Server;

var builder = WebApplication.CreateSlimBuilder(args);
var opts = Options.From(builder.Configuration);

// "*" listens on IPv6 and IPv4 together (IPv4 only where IPv6 is off, e.g. some containers).
// IPv4-only made every "localhost" caller on Windows wait ~2 s for the IPv6 attempt to fail.
builder.WebHost.UseUrls($"http://*:{opts.Port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, StationJson.Default));
builder.Services.AddCors();
builder.Services.AddSingleton(opts);
builder.Services.AddSingleton(new Music(
    new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.GZip, PooledConnectionLifetime = TimeSpan.FromMinutes(10) })
    { Timeout = TimeSpan.FromSeconds(15) }, opts));
if (opts.ResolverUrl is null) builder.Services.AddSingleton<IResolver>(new Resolver(opts));
else builder.Services.AddSingleton(new RemoteResolver(opts.ResolverUrl, opts.ResolverToken));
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
Console.WriteLine($"Station server {Options.Version} on port {opts.Port}");
Console.WriteLine($"  web client: {(webFound ? opts.WebDir : "not found (API only)")}");
// Checked in the background: a cold yt-dlp start can take seconds, and the server should answer at once.
string? ytdlpVersion = null;
if (opts.ResolverUrl is not null) Console.WriteLine($"  audio: yt-resolver at {opts.ResolverUrl}");
else _ = Resolver.Version(opts.YtDlp).ContinueWith(t =>
{
    ytdlpVersion = t.Result;
    Console.WriteLine(ytdlpVersion is null
        ? $"  WARNING: yt-dlp not found (\"{opts.YtDlp}\"). Browsing works, playback will not. Install yt-dlp or set STATION_YTDLP."
        : $"  yt-dlp {ytdlpVersion}");
}, TaskScheduler.Default);

// The TV app runs from file:// and the Windows app from a local origin, so any origin may call.
app.UseCors(p => p.AllowAnyOrigin().WithMethods("GET", "HEAD", "OPTIONS").WithHeaders("Range").WithExposedHeaders("Content-Range", "Content-Length", "Accept-Ranges"));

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
        },
    });
}

var api = app.MapGroup("/api");

static IResult Bad(string why) => Results.Json(new ErrorResponse(why), StationJson.Default.ErrorResponse, statusCode: 400);
static IResult Upstream(string why) => Results.Json(new ErrorResponse(why), StationJson.Default.ErrorResponse, statusCode: 502);

// Every handler goes through here, so a YouTube hiccup becomes a clean 502, never a crash page.
static async Task<IResult> Guard(Func<Task<IResult>> f)
{
    try { return await f(); }
    catch (UpstreamException e) when (e.Message == "not found") { return Results.Json(new ErrorResponse("not found"), StationJson.Default.ErrorResponse, statusCode: 404); }
    catch (UpstreamException e) { return Upstream(e.Message); }
    catch (ResolveException e) { return Upstream(e.Message); }
    catch (HttpRequestException e) { return Upstream("YouTube unreachable: " + e.Message); }
    catch (TaskCanceledException) { return Upstream("YouTube timed out"); }
}

api.MapGet("/info", async Task<IResult> (HttpContext ctx) =>
{
    var remote = ctx.RequestServices.GetService<RemoteResolver>();
    var extractor = remote is not null ? await remote.Extractor(ctx.RequestAborted) : ytdlpVersion is not null;
    return Results.Json(new InfoResponse("station", Options.Version, extractor), StationJson.Default.InfoResponse);
});

api.MapGet("/home", (Music m) => Guard(async () => Results.Json(await m.Home(), StationJson.Default.HomeResult)));

api.MapGet("/search", (Music m, string? q) => Guard(async () =>
{
    q = q?.Trim();
    if (string.IsNullOrEmpty(q) || q.Length > 200) return Bad("q must be 1-200 characters");
    return Results.Json(await m.Search(q), StationJson.Default.SearchResult);
}));

api.MapGet("/album/{id}", (Music m, string id) => Guard(async () =>
{
    if (!Ids.Browse(id) || !id.StartsWith("MPREb", StringComparison.Ordinal)) return Bad("invalid album id");
    return Results.Json(await m.Collection(id), StationJson.Default.Collection);
}));

api.MapGet("/playlist/{id}", (Music m, string id) => Guard(async () =>
{
    if (!Ids.Browse(id)) return Bad("invalid playlist id");
    var browseId = id.StartsWith("VL", StringComparison.Ordinal) ? id : "VL" + id;
    return Results.Json(await m.Collection(browseId), StationJson.Default.Collection);
}));

api.MapGet("/artist/{id}", (Music m, string id) => Guard(async () =>
{
    if (!Ids.Browse(id)) return Bad("invalid artist id");
    return Results.Json(await m.Artist(id), StationJson.Default.ArtistPage);
}));

api.MapGet("/radio", (Music m, string? id, string? list, string? cont) => Guard(async () =>
{
    if (id is null && list is null) return Bad("id or list is required");
    if (id is not null && !Ids.Video(id)) return Bad("invalid id");
    if (list is not null && !Ids.Browse(list)) return Bad("invalid list");
    if (cont is not null && !Ids.Continuation(cont)) return Bad("invalid cont");
    return Results.Json(await m.Radio(id, list, cont), StationJson.Default.RadioResult);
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

app.MapFallback("/api/{**rest}", () => Results.Json(new ErrorResponse("not found"), StationJson.Default.ErrorResponse, statusCode: 404));

var index = Path.Combine(opts.WebDir, "index.html");
app.MapFallback((HttpContext http) =>
{
    if (!HttpMethods.IsGet(http.Request.Method)) return Results.NotFound();
    if (!File.Exists(index)) return Results.Text("Station server is running. No web client was found (STATION_WEB).\n");
    http.Response.Headers.CacheControl = "no-cache";
    return Results.File(index, "text/html");
});

app.Run();

public partial class Program;

static partial class Ids
{
    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")] private static partial Regex VideoRe();
    [GeneratedRegex("^[A-Za-z0-9_-]{2,128}$")] private static partial Regex BrowseRe();
    [GeneratedRegex("^[A-Za-z0-9_%=-]{1,4096}$")] private static partial Regex ContRe();

    public static bool Video(string s) => VideoRe().IsMatch(s);
    public static bool Browse(string s) => BrowseRe().IsMatch(s);
    public static bool Continuation(string s) => ContRe().IsMatch(s);
}
