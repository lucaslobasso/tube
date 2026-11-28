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
        Assert.True(o.LegacyCookies); // only noticed, to say it was replaced
    }

    [Fact]
    public void Options_prefer_TUBE_then_STATION_then_TUNEBOX()
    {
        Assert.Equal(9002, Opts(("STATION_PORT", "9002"), ("TUNEBOX_PORT", "9001")).Port);
        Assert.Equal(9000, Opts(("TUBE_PORT", "9000"), ("STATION_PORT", "9002"), ("TUNEBOX_PORT", "9001")).Port);
        Assert.Equal(7336, Opts().Port);
        Assert.Null(Opts().ResolverToken);
        Assert.False(Opts().LegacyCookies);
        Assert.True(Opts(("TUBE_RESOLVER_ACCOUNT_TOKEN", "s3")).LegacyCookies);
    }

    [Fact]
    public void Options_read_google_sign_in_and_the_data_folder_under_TUBE_names_only()
    {
        var none = Opts();
        Assert.False(none.LoginAvailable);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "data"), none.DataDir);
        Assert.False(Opts(("TUBE_GOOGLE_CLIENT_ID", "id")).LoginAvailable); // both halves are needed
        Assert.False(Opts(("STATION_GOOGLE_CLIENT_ID", "id"), ("STATION_GOOGLE_CLIENT_SECRET", "s")).LoginAvailable);
        var o = Opts(("TUBE_GOOGLE_CLIENT_ID", " id.apps.googleusercontent.com "), ("TUBE_GOOGLE_CLIENT_SECRET", "s"), ("TUBE_DATA", "/data"));
        Assert.True(o.LoginAvailable);
        Assert.Equal("id.apps.googleusercontent.com", o.GoogleClientId);
        Assert.Equal("/data", o.DataDir);
    }

    [Fact]
    public void Audio_hosts_are_only_googlevideo()
    {
        Assert.True(Resolver.IsYouTubeMedia("rr1---sn-abc.googlevideo.com"));
        Assert.False(Resolver.IsYouTubeMedia("evil.example"));
        Assert.False(Resolver.IsYouTubeMedia("googlevideo.com.evil.example"));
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
