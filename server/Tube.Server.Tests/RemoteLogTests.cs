using System.Net;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Tube.Server.Tests;

public class RemoteLogLogicTests
{
    private static LogBody Body(string? device, params LogEntryIn[] entries) => new(device, [.. entries]);

    [Fact]
    public void Clean_replaces_control_characters_and_caps_length()
    {
        Assert.Equal("a b c", RemoteLog.Clean("a\nb\u0007c", 100));
        Assert.Equal("", RemoteLog.Clean(null, 10));
        var cut = RemoteLog.Clean(new string('x', 5000), RemoteLog.MaxMsg);
        Assert.Equal(RemoteLog.MaxMsg, cut.Length);
        Assert.EndsWith("…", cut);
    }

    [Theory]
    [InlineData("Samsung TV UN55AU7000", "Samsung_TV_UN55AU7000")]
    [InlineData("", "unknown")]
    [InlineData(null, "unknown")]
    [InlineData("tv\n; rm -rf", "tv___rm_-rf")]
    public void CleanDevice_is_grep_friendly(string? input, string expected) => Assert.Equal(expected, RemoteLog.CleanDevice(input));

    [Fact]
    public void Tags_and_levels_are_normalised()
    {
        Assert.Equal("reader", RemoteLog.CleanTag("Reader!"));
        Assert.Equal("app", RemoteLog.CleanTag("***"));
        Assert.Equal(RemoteLog.MaxTag, RemoteLog.CleanTag(new string('a', 100)).Length);
        Assert.Equal("error", RemoteLog.CleanLevel("error"));
        Assert.Equal("info", RemoteLog.CleanLevel("fatal"));
        Assert.Equal("info", RemoteLog.CleanLevel(null));
    }

    [Fact]
    public void Validate_rejects_missing_or_oversized_bodies()
    {
        Assert.NotNull(RemoteLog.Validate(null));
        Assert.NotNull(RemoteLog.Validate(new LogBody("tv", null)));
        Assert.NotNull(RemoteLog.Validate(Body("tv", new LogEntryIn(1, "info", "x", null))));
        var many = Enumerable.Range(0, RemoteLog.MaxEntriesPerPost + 1).Select(i => new LogEntryIn(i, "info", "x", "m")).ToArray();
        Assert.NotNull(RemoteLog.Validate(Body("tv", many)));
        Assert.Null(RemoteLog.Validate(Body("tv", new LogEntryIn(1, "info", "reader", "ok"))));
    }

    [Fact]
    public void Add_prints_tvlog_lines_and_keeps_a_ring_of_500()
    {
        var output = new StringWriter();
        var log = new RemoteLog(output);
        log.Add("10.0.0.5", Body("Samsung TV", new LogEntryIn(42, "warn", "reader", "page image failed\nreally")));
        Assert.Equal("tvlog Samsung_TV warn reader: page image failed really" + Environment.NewLine, output.ToString());

        for (var i = 0; i < 12; i++)
            log.Add("10.0.0." + i, Body("tv", Enumerable.Range(0, 50).Select(j => new LogEntryIn(j, "info", "t", "m" + j)).ToArray()));
        var all = log.Snapshot();
        Assert.Equal(RemoteLog.Capacity, all.Count);
        Assert.Equal("m49", all[^1].Msg);
    }

    [Fact]
    public void Add_caps_entries_per_client_per_minute()
    {
        var output = new StringWriter();
        var now = new DateTimeOffset(2026, 11, 22, 4, 0, 0, TimeSpan.Zero);
        var log = new RemoteLog(output, () => now);
        var batch = Body("tv", Enumerable.Range(0, 50).Select(j => new LogEntryIn(j, "info", "t", "m")).ToArray());
        var taken = 0;
        for (var i = 0; i < 7; i++) taken += log.Add("10.0.0.1", batch);
        Assert.Equal(RemoteLog.PerClientPerMinute, taken);
        Assert.Single(log.Snapshot(), l => l.Tag == "rlog" && l.Level == "warn");
        Assert.Equal(50, log.Add("10.0.0.2", batch)); // other clients are not affected
        now = now.AddMinutes(1);
        Assert.Equal(50, log.Add("10.0.0.1", batch)); // a new minute starts over
    }
}

public class RemoteLogApiTests : IDisposable
{
    private readonly TubeApp _app = new();
    private readonly StringWriter _output = new();
    private readonly HttpClient _http;

    public RemoteLogApiTests()
    {
        _http = _app.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<RemoteLog>();
            s.AddSingleton(new RemoteLog(_output));
        })).CreateClient();
    }

    public void Dispose() => _app.Dispose();

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    [Theory]
    [InlineData("/api/stream/IluRBvnYMoY")]
    [InlineData("/api/prepare/IluRBvnYMoY")]
    public async Task Audio_is_503_without_yt_resolver(string path)
    {
        var res = await _http.GetAsync(path);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Contains("yt-resolver is not configured (TUBE_RESOLVER_URL)", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Post_writes_tvlog_lines_without_any_login()
    {
        var res = await _http.PostAsync("/api/log", Json(
            "{\"device\":\"Samsung TV UN55AU7000\",\"entries\":[{\"t\":1,\"level\":\"info\",\"tag\":\"reader\",\"msg\":\"chapter 12 opened\"}," +
            "{\"t\":2,\"level\":\"error\",\"tag\":\"console\",\"msg\":\"boom\"}]}"));
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var text = _output.ToString();
        Assert.Contains("tvlog Samsung_TV_UN55AU7000 info reader: chapter 12 opened", text);
        Assert.Contains("tvlog Samsung_TV_UN55AU7000 error console: boom", text);
    }

    [Fact]
    public async Task The_TV_app_may_post_the_log_from_file_origin()
    {
        // The TV page is file:// (Origin: null): the preflight must allow POST + Content-Type, and the log needs no X-Tube-Account.
        var pre = new HttpRequestMessage(HttpMethod.Options, "/api/log");
        pre.Headers.Add("Origin", "null");
        pre.Headers.Add("Access-Control-Request-Method", "POST");
        pre.Headers.Add("Access-Control-Request-Headers", "content-type");
        var res = await _http.SendAsync(pre);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Equal("*", res.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Contains("POST", res.Headers.GetValues("Access-Control-Allow-Methods").Single());
    }

    [Fact]
    public async Task The_log_cannot_be_read_back()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/api/log")).StatusCode);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"device\":\"tv\"}")]
    [InlineData("{\"device\":\"tv\",\"entries\":[{\"level\":\"info\"}]}")]
    public async Task Post_rejects_bad_bodies(string body)
    {
        var res = await _http.PostAsync("/api/log", Json(body));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Post_rejects_bodies_over_64_KB()
    {
        var big = "{\"device\":\"tv\",\"entries\":[{\"msg\":\"" + new string('x', RemoteLog.MaxBodyBytes) + "\"}]}";
        var res = await _http.PostAsync("/api/log", Json(big));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, res.StatusCode);
        Assert.Equal("", _output.ToString());
    }

    [Fact]
    public async Task Tv_files_are_no_cache_cors_open_and_never_the_spa_shell()
    {
        Directory.CreateDirectory(Path.Combine(_app.WebDir, "tv"));
        File.WriteAllText(Path.Combine(_app.WebDir, "tv", "manifest.json"), "{\"version\":\"abc\"}");
        var http = _http;
        var ok = await http.GetAsync("/tv/manifest.json");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("no-cache", ok.Headers.CacheControl?.ToString());
        Assert.Equal("*", ok.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("{\"version\":\"abc\"}", await ok.Content.ReadAsStringAsync());

        var missing = await http.GetAsync("/tv/app.js");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.DoesNotContain("tube-index", await missing.Content.ReadAsStringAsync());
    }
}

/// <summary>The real host (Program) with a temp web dir; nothing here reaches YouTube.</summary>
public sealed class TubeApp : WebApplicationFactory<Program>
{
    public string WebDir { get; } = Directory.CreateTempSubdirectory("tube-web-").FullName;

    public TubeApp() => File.WriteAllText(Path.Combine(WebDir, "index.html"), "<html>tube-index</html>");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("TUBE_WEB", WebDir);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(WebDir, true); } catch (IOException) { /* temp dir */ }
    }
}
