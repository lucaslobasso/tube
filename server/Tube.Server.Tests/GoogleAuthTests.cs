using System.Net;
using System.Text.Json;

namespace Tube.Server.Tests;

public class GoogleAuthTests : IDisposable
{
    const string ClientId = "123-abc.apps.googleusercontent.com";
    const string Secret = "GOCSPX-client-secret";
    const string DeviceCode = "AH-1Ng-device-code-secret";
    const string Refresh = "1//refresh-secret";

    readonly TempDir dir = new();
    readonly ManualClock clock = new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
    readonly StringWriter log = new();
    readonly List<TimeSpan> delays = [];

    public void Dispose() => dir.Dispose();

    static readonly string DeviceAnswer =
        "{\"device_code\":\"" + DeviceCode + "\",\"user_code\":\"GQVQ-JKEC\",\"verification_url\":\"https://www.google.com/device\",\"expires_in\":1800,\"interval\":5}";

    static string TokenAnswer(string access, int expiresIn = 3599, bool withRefresh = true) =>
        "{\"access_token\":\"" + access + "\",\"expires_in\":" + expiresIn + (withRefresh ? ",\"refresh_token\":\"" + Refresh + "\"" : "") +
        ",\"scope\":\"https://www.googleapis.com/auth/youtube\",\"token_type\":\"Bearer\"}";

    const string ChannelAnswer = "{\"kind\":\"youtube#channelListResponse\",\"items\":[{\"kind\":\"youtube#channel\",\"id\":\"UCme\",\"snippet\":{\"title\":\"Lucas Music\"}}]}";

    GoogleAuth Auth(FakeHttp http, Func<TimeSpan, CancellationToken, Task>? delay = null, string? id = ClientId, string? secret = Secret) =>
        new(id, secret, dir.Path, new HttpClient(http), clock, log, delay ?? ((d, _) => { lock (delays) delays.Add(d); return Task.CompletedTask; }));

    /// <summary>Device code, then the given poll answers in order, then channels.list.</summary>
    static FakeHttp Flow(params (HttpStatusCode, string)[] polls)
    {
        var i = 0;
        return new FakeHttp(r =>
        {
            if (r.Url.StartsWith("https://oauth2.googleapis.com/device/code")) return (HttpStatusCode.OK, DeviceAnswer);
            if (r.Url.StartsWith("https://oauth2.googleapis.com/token")) return polls[Math.Min(i++, polls.Length - 1)];
            if (r.Url.StartsWith("https://www.googleapis.com/youtube/v3/channels")) return (HttpStatusCode.OK, ChannelAnswer);
            if (r.Url.StartsWith("https://oauth2.googleapis.com/revoke")) return (HttpStatusCode.OK, "{}");
            return (HttpStatusCode.NotFound, "{}");
        });
    }

    static (HttpStatusCode, string) Err(HttpStatusCode code, string error) => (code, "{\"error\":\"" + error + "\",\"error_description\":\"x\"}");

    [Fact]
    public async Task Device_flow_polls_through_pending_and_slow_down_then_stores_the_refresh_token_and_name()
    {
        var http = Flow(Err(HttpStatusCode.BadRequest, "authorization_pending"), Err(HttpStatusCode.Forbidden, "slow_down"), (HttpStatusCode.OK, TokenAnswer("ya29.access-1")));
        var release = new TaskCompletionSource();
        var auth = Auth(http, async (d, ct) => { lock (delays) delays.Add(d); await release.Task.WaitAsync(ct); });
        Assert.Equal("anonymous", auth.State);

        var info = await auth.Login();
        Assert.Equal("pending", info.State);
        Assert.Equal("GQVQ-JKEC", info.UserCode);
        Assert.Equal("https://www.google.com/device", info.VerificationUrl);
        Assert.Equal(1_800_000_000 + 1800, info.ExpiresAt);
        Assert.True(info.LoginAvailable);
        var device = http.To("device/code").Single();
        Assert.Equal(ClientId, device.Form("client_id"));
        Assert.Equal("https://www.googleapis.com/auth/youtube", device.Form("scope"));

        release.SetResult();
        await auth.Polling!;

        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)], delays);
        var polls = http.To("oauth2.googleapis.com/token");
        Assert.Equal(3, polls.Count);
        Assert.All(polls, p =>
        {
            Assert.Equal("urn:ietf:params:oauth:grant-type:device_code", p.Form("grant_type"));
            Assert.Equal(DeviceCode, p.Form("device_code"));
            Assert.Equal(Secret, p.Form("client_secret"));
        });
        Assert.Equal("signedIn", auth.State);
        Assert.True(auth.SignedIn);
        Assert.Equal("Lucas Music", auth.Name);
        Assert.Equal("ya29.access-1", http.To("youtube/v3/channels").Single().Bearer);

        using var stored = JsonDocument.Parse(File.ReadAllText(dir.GoogleJson));
        Assert.Equal(Refresh, stored.RootElement.GetProperty("refreshToken").GetString());
        Assert.Equal("Lucas Music", stored.RootElement.GetProperty("name").GetString());
        Assert.False(File.Exists(dir.GoogleJson + ".tmp"));

        // The access token from the sign-in is used without a refresh.
        Assert.Equal("ya29.access-1", await auth.AccessToken());
        Assert.Equal(3, http.To("oauth2.googleapis.com/token").Count);

        // A restart reads the file back.
        var again = Auth(Flow());
        Assert.Equal("signedIn", again.State);
        Assert.Equal("Lucas Music", again.Name);
    }

    [Theory]
    [InlineData("access_denied")]
    [InlineData("expired_token")]
    public async Task A_refused_or_expired_code_goes_back_to_anonymous_with_the_error(string error)
    {
        var http = Flow(Err(HttpStatusCode.BadRequest, "authorization_pending"), Err(HttpStatusCode.Forbidden, error));
        var auth = Auth(http);
        await auth.Login();
        await auth.Polling!;
        var info = auth.Info();
        Assert.Equal("anonymous", info.State);
        Assert.Equal(error, info.Error);
        Assert.Null(info.UserCode);
        Assert.False(File.Exists(dir.GoogleJson));
    }

    [Fact]
    public async Task Polling_stops_when_the_code_expires()
    {
        var auth = Auth(Flow(Err(HttpStatusCode.BadRequest, "authorization_pending")), (d, _) => { clock.Now += TimeSpan.FromMinutes(10); return Task.CompletedTask; });
        await auth.Login();
        await auth.Polling!;
        Assert.Equal("anonymous", auth.State);
        Assert.Equal("expired_token", auth.Info().Error);
    }

    [Fact]
    public async Task A_new_login_cancels_the_pending_one()
    {
        var auth = Auth(Flow(Err(HttpStatusCode.BadRequest, "authorization_pending")), (d, ct) => Task.Delay(Timeout.Infinite, ct));
        await auth.Login();
        var first = auth.Polling!;
        await auth.Login();
        await first; // cancelled, ends quietly
        Assert.Equal("pending", auth.State);
        Assert.NotSame(first, auth.Polling);
        await auth.Logout();
        await auth.Polling!;
        Assert.Equal("anonymous", auth.State);
    }

    [Fact]
    public async Task Login_is_unavailable_without_both_client_halves()
    {
        dir.SignedIn();
        var auth = Auth(Flow(), id: ClientId, secret: null);
        Assert.False(auth.LoginAvailable);
        Assert.Equal("anonymous", auth.State); // a stored token is ignored while sign-in is off
        Assert.False(auth.SignedIn);
        await Assert.ThrowsAsync<InvalidOperationException>(() => auth.Login());
        await Assert.ThrowsAsync<AccountException>(() => auth.AccessToken());
    }

    [Fact]
    public async Task The_access_token_is_refreshed_when_less_than_a_minute_is_left()
    {
        dir.SignedIn();
        var n = 0;
        var http = new FakeHttp(r => r.Url.Contains("/token") ? (HttpStatusCode.OK, TokenAnswer("ya29.fresh-" + ++n, 3600, withRefresh: false)) : (HttpStatusCode.NotFound, "{}"));
        var auth = Auth(http);
        Assert.Equal("ya29.fresh-1", await auth.AccessToken()); // nothing cached after a restart
        var r1 = http.Requests.Single();
        Assert.Equal("refresh_token", r1.Form("grant_type"));
        Assert.Equal(Refresh, r1.Form("refresh_token"));

        clock.Now += TimeSpan.FromSeconds(3500);
        Assert.Equal("ya29.fresh-1", await auth.AccessToken()); // 100 s left: still fine
        clock.Now += TimeSpan.FromSeconds(50);
        Assert.Equal("ya29.fresh-2", await auth.AccessToken()); // 50 s left: refreshed
        Assert.Equal("ya29.fresh-3", await auth.AccessToken(rejected: "ya29.fresh-2")); // forced after a 401
        Assert.Equal("ya29.fresh-3", await auth.AccessToken(rejected: "ya29.fresh-2")); // someone already refreshed
        Assert.Equal(3, http.Requests.Count);
    }

    [Fact]
    public async Task Concurrent_callers_share_one_refresh()
    {
        dir.SignedIn();
        var gate = new TaskCompletionSource();
        var http = new FakeHttp(async r =>
        {
            await gate.Task;
            return (HttpStatusCode.OK, TokenAnswer("ya29.shared", 3600, withRefresh: false));
        });
        var auth = Auth(http);
        var calls = Enumerable.Range(0, 8).Select(_ => auth.AccessToken()).ToList();
        await Task.Delay(50);
        gate.SetResult();
        var tokens = await Task.WhenAll(calls);
        Assert.All(tokens, t => Assert.Equal("ya29.shared", t));
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task Invalid_grant_marks_the_account_expired_and_keeps_the_file()
    {
        dir.SignedIn();
        var http = new FakeHttp(_ => Err(HttpStatusCode.BadRequest, "invalid_grant"));
        var auth = Auth(http);
        var e = await Assert.ThrowsAsync<AccountException>(() => auth.AccessToken());
        Assert.Equal("expired", e.State);
        Assert.Equal("expired", auth.State);
        Assert.False(auth.SignedIn);
        Assert.True(File.Exists(dir.GoogleJson));
        Assert.Contains("\"expired\":true", File.ReadAllText(dir.GoogleJson));
        // No more refresh attempts until the user signs in again, and a restart stays expired.
        await Assert.ThrowsAsync<AccountException>(() => auth.AccessToken());
        Assert.Single(http.Requests);
        Assert.Equal("expired", Auth(http).State);
    }

    [Fact]
    public async Task A_new_sign_in_overwrites_an_expired_one()
    {
        dir.SignedIn(refresh: "1//old", expired: true);
        var auth = Auth(Flow((HttpStatusCode.OK, TokenAnswer("ya29.new"))));
        Assert.Equal("expired", auth.State);
        await auth.Login();
        await auth.Polling!;
        Assert.Equal("signedIn", auth.State);
        Assert.Contains(Refresh, File.ReadAllText(dir.GoogleJson));
        Assert.DoesNotContain("1//old", File.ReadAllText(dir.GoogleJson));
    }

    [Fact]
    public async Task Logout_revokes_deletes_the_file_and_goes_anonymous()
    {
        dir.SignedIn();
        var http = Flow();
        var auth = Auth(http);
        var info = await auth.Logout();
        Assert.Equal("anonymous", info.State);
        Assert.False(File.Exists(dir.GoogleJson));
        var revoke = http.To("oauth2.googleapis.com/revoke").Single();
        Assert.Equal("POST", revoke.Method);
        Assert.Equal(Refresh, revoke.Query("token"));
        await Assert.ThrowsAsync<AccountException>(() => auth.AccessToken());
    }

    [Fact]
    public async Task Logout_ignores_a_failed_revoke()
    {
        dir.SignedIn();
        var auth = Auth(new FakeHttp((Func<FakeHttp.Req, (HttpStatusCode, string)>)(_ => throw new HttpRequestException("offline"))));
        Assert.Equal("anonymous", (await auth.Logout()).State);
        Assert.False(File.Exists(dir.GoogleJson));
    }

    [Fact]
    public async Task Tokens_codes_and_the_secret_never_reach_the_log()
    {
        var http = Flow(Err(HttpStatusCode.Forbidden, "slow_down"), (HttpStatusCode.OK, TokenAnswer("ya29.access-secret", 30)));
        var console = new StringWriter();
        var original = Console.Out;
        Console.SetOut(console);
        try
        {
            var auth = Auth(http);
            await auth.Login();
            await auth.Polling!;
            await auth.AccessToken(); // expires in 30 s: refreshes
            await auth.Logout();
        }
        finally { Console.SetOut(original); }
        var text = log + console.ToString();
        Assert.Contains("signed in to Google as Lucas Music", text);
        foreach (var secret in new[] { Secret, DeviceCode, Refresh, "ya29.access-secret", "GQVQ-JKEC" })
            Assert.DoesNotContain(secret, text);
    }
}
