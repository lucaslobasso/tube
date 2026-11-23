using Microsoft.Extensions.Configuration;

namespace Tube.Server.Tests;

public class LogicTests
{
    static Options Opts(params (string k, string v)[] env) =>
        Options.From(new ConfigurationBuilder()
            .AddInMemoryCollection(env.Select(e => new KeyValuePair<string, string?>(e.k, e.v))).Build());

    [Fact]
    public void Options_read_the_deprecated_TUNEBOX_names_as_a_fallback()
    {
        var o = Opts(("TUNEBOX_PORT", "9001"), ("TUNEBOX_RESOLVER_URL", "http://r:1/"), ("TUNEBOX_RESOLVER_TOKEN", " t "));
        Assert.Equal(9001, o.Port);
        Assert.Equal("http://r:1", o.ResolverUrl);
        Assert.Equal("t", o.ResolverToken);
    }

    [Fact]
    public void Options_read_the_deprecated_STATION_names_as_a_fallback()
    {
        var o = Opts(("STATION_PORT", "9003"), ("STATION_RESOLVER_URL", "http://s:2"), ("STATION_COOKIES", "/c.txt"));
        Assert.Equal(9003, o.Port);
        Assert.Equal("http://s:2", o.ResolverUrl);
        Assert.Equal("/c.txt", o.Cookies);
    }

    [Fact]
    public void Options_prefer_TUBE_then_STATION_then_TUNEBOX()
    {
        Assert.Equal(9002, Opts(("STATION_PORT", "9002"), ("TUNEBOX_PORT", "9001")).Port);
        Assert.Equal(9000, Opts(("TUBE_PORT", "9000"), ("STATION_PORT", "9002"), ("TUNEBOX_PORT", "9001")).Port);
        Assert.Equal(7336, Opts().Port);
        Assert.Null(Opts().ResolverToken);
        Assert.Null(Opts().Cookies);
        Assert.Null(Opts().ResolverAccountToken);
        var a = Opts(("TUBE_COOKIES", " /data/cookies.txt "), ("TUBE_RESOLVER_ACCOUNT_TOKEN", "s3"));
        Assert.Equal("/data/cookies.txt", a.Cookies);
        Assert.Equal("s3", a.ResolverAccountToken);
    }

    [Theory]
    [InlineData("bytes=0-", 0L, null)]
    [InlineData("bytes=100-199", 100L, 199L)]
    [InlineData(" bytes=5-5 ", 5L, 5L)]
    public void ParseRange_accepts_single_ranges(string header, long start, long? end)
    {
        var r = MediaClient.ParseRange(header);
        Assert.NotNull(r);
        Assert.Equal(start, r!.Value.start);
        Assert.Equal(end, r.Value.end);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bytes=-500")]
    [InlineData("bytes=0-1,5-6")]
    [InlineData("bytes=9-3")]
    [InlineData("items=0-1")]
    public void ParseRange_rejects_the_rest(string? header) => Assert.Null(MediaClient.ParseRange(header));

    [Fact]
    public void Resolver_accepts_only_googlevideo_https()
    {
        var src = Resolver.Source("https://rr1---sn-abc.googlevideo.com/videoplayback?expire=1795028230&itag=140", "m4a");
        Assert.Equal("audio/mp4", src.MimeType);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1795028230), src.Expires);
        Assert.Throws<ResolveException>(() => Resolver.Source("http://rr1.googlevideo.com/x", "m4a"));
        Assert.Throws<ResolveException>(() => Resolver.Source("https://evil.example/x?.googlevideo.com", "m4a"));
        Assert.Throws<ResolveException>(() => Resolver.Source("file:///etc/passwd", "m4a"));
    }

    [Theory]
    [InlineData("https://lh3.googleusercontent.com/abc=w226-h226", true)]
    [InlineData("https://yt3.ggpht.com/abc", true)]
    [InlineData("https://i.ytimg.com/vi/x/hq.jpg", true)]
    [InlineData("https://music.youtube.com/image/mixart?r=abc", true)]
    [InlineData("https://music.youtube.com/youtubei/v1/browse", false)]
    [InlineData("https://www.gstatic.com/youtube/media/ytm/images/artist_avatar.png", true)]
    [InlineData("https://www.gstatic.com/other/x.png", false)]
    [InlineData("http://lh3.googleusercontent.com/abc", false)]
    [InlineData("https://lh3.googleusercontent.com:8443/abc", false)]
    [InlineData("https://googleusercontent.com.evil.example/abc", false)]
    [InlineData("https://evil.example/?h=.googleusercontent.com", false)]
    [InlineData("https://127.0.0.1/abc", false)]
    [InlineData("not a url", false)]
    public void Image_proxy_only_fetches_google_image_hosts(string url, bool ok) => Assert.Equal(ok, Images.Allowed(url, out _));

    [Fact]
    public void Resolver_skips_tv_clients_until_a_url_was_refused()
    {
        var normal = Resolver.Args("IluRBvnYMoY", "default,-tv", false);
        Assert.Contains("youtube:player_client=default,-tv", normal);
        Assert.Equal("https://music.youtube.com/watch?v=IluRBvnYMoY", normal[^1]);
        Assert.Equal("--", normal[^2]);
        var retry = Resolver.Args("IluRBvnYMoY", "default,-tv", true);
        Assert.DoesNotContain("--extractor-args", retry);
        Assert.DoesNotContain("--extractor-args", Resolver.Args("IluRBvnYMoY", "", false));
    }

    [Fact]
    public void Resolver_low_selects_the_smallest_aac_and_keeps_its_own_cache_key()
    {
        var low = Resolver.Args("IluRBvnYMoY", "default", false, low: true);
        Assert.Equal("bestaudio[ext=m4a][abr<=64]/worstaudio[ext=m4a]/worstaudio", low[low.IndexOf("-f") + 1]);
        var normal = Resolver.Args("IluRBvnYMoY", "default", false);
        Assert.Equal("bestaudio[ext=m4a]/bestaudio[acodec^=mp4a]/bestaudio", normal[normal.IndexOf("-f") + 1]);
        Assert.NotEqual(Resolver.Key("IluRBvnYMoY", false), Resolver.Key("IluRBvnYMoY", true));
    }

    [Fact]
    public void Remote_resolver_adds_q_low_only_when_asked()
    {
        Assert.Equal("?kind=audio", RemoteResolver.Query(false));
        Assert.Equal("?kind=audio&q=low", RemoteResolver.Query(true));
    }

    [Fact]
    public void Quote_escapes_json()
    {
        Assert.Equal("\"a\\\"b\\\\c\\u000a\"", Music.Quote("a\"b\\c\n"));
    }

    [Fact]
    public async Task Cache_shares_one_fetch_and_forgets_failures()
    {
        var cache = new TtlCache<int>(10);
        var calls = 0;
        var gate = new TaskCompletionSource();
        async Task<int> Fetch() { Interlocked.Increment(ref calls); await gate.Task; return 7; }

        var a = cache.Get("k", Fetch, _ => TimeSpan.FromMinutes(1));
        var b = cache.Get("k", Fetch, _ => TimeSpan.FromMinutes(1));
        gate.SetResult();
        Assert.Equal(7, await a);
        Assert.Equal(7, await b);
        Assert.Equal(1, calls);

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.Get("bad", () => Task.FromException<int>(new InvalidOperationException()), _ => TimeSpan.FromMinutes(1)));
        Assert.Equal(3, await cache.Get("bad", () => Task.FromResult(3), _ => TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task Cache_refetches_after_expiry()
    {
        var cache = new TtlCache<int>(10);
        var n = 0;
        Assert.Equal(1, await cache.Get("k", () => Task.FromResult(++n), _ => TimeSpan.Zero));
        Assert.Equal(2, await cache.Get("k", () => Task.FromResult(++n), _ => TimeSpan.Zero));
    }
}
