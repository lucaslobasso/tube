using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Transit;

namespace Tube.Server.Tests;

/// <summary>The transit PIN gate wired into the real host (Program). Nothing here reaches YouTube.</summary>
public sealed class PinGateTests : IDisposable
{
    const string DeviceKey = "test-device-key";
    readonly string _dir = Directory.CreateTempSubdirectory("tube-gate-").FullName;
    readonly TubeApp _plain = new();

    public void Dispose()
    {
        _plain.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { /* temp dir */ }
    }

    HttpClient Gate(bool withUser, bool on = true)
    {
        var users = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
        var o = new TransitAuthOptions { AppName = "Tube", Secret = on ? "test-secret" : null, DeviceKey = DeviceKey, UsersPath = users };
        if (withUser)
        {
            var u = new TransitUser { Name = "kai", Version = 1 };
            TransitAuth.SetPin(u, "1234", 1000);
            File.WriteAllText(users, JsonSerializer.Serialize(new { users = new[] { new { name = u.Name, pinHash = u.PinHash, salt = u.Salt, iterations = u.Iterations, version = u.Version } } }));
        }
        return _plain.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<TransitAuth>();
            s.RemoveAll<TransitAuthOptions>();
            s.AddSingleton(o);
            s.AddSingleton(new TransitAuth(o));
        })).CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    [Fact]
    public async Task Gate_off_everything_passes()
    {
        var http = Gate(withUser: true, on: false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync("/api/stream/IluRBvnYMoY")).StatusCode); // no resolver, but not 401
        var state = await http.GetFromJsonAsync<JsonElement>("/api/auth/state");
        Assert.False(state.GetProperty("required").GetBoolean());
    }

    [Fact]
    public async Task Gate_on_without_any_user_is_not_required()
    {
        var http = Gate(withUser: false);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync("/api/prepare/IluRBvnYMoY")).StatusCode);
    }

    [Theory]
    [InlineData("/api/info")]
    [InlineData("/api/home")]
    [InlineData("/api/stream/IluRBvnYMoY")]
    [InlineData("/api/img?u=https://i.ytimg.com/vi/x/hq.jpg")]
    [InlineData("/api/account")]
    public async Task Gate_on_api_needs_sign_in(string path)
    {
        var http = Gate(withUser: true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Gate_on_open_paths_stay_open()
    {
        var http = Gate(withUser: true);
        var state = await http.GetFromJsonAsync<JsonElement>("/api/auth/state");
        Assert.True(state.GetProperty("required").GetBoolean());
        Assert.False(state.GetProperty("signedIn").GetBoolean());
        var log = await http.PostAsync("/api/log", new StringContent("{\"device\":\"tv\",\"entries\":[]}", Encoding.UTF8, "application/json"));
        Assert.NotEqual(HttpStatusCode.Unauthorized, log.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/")).StatusCode); // the SPA draws the gate
    }

    [Fact]
    public async Task Device_key_and_media_token_pass()
    {
        var http = Gate(withUser: true);
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/prepare/IluRBvnYMoY");
        req.Headers.Add("X-Transit-Device", DeviceKey);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.SendAsync(req)).StatusCode);

        var tokReq = new HttpRequestMessage(HttpMethod.Get, "/api/auth/token");
        tokReq.Headers.Add("X-Transit-Device", DeviceKey);
        var tok = (await (await http.SendAsync(tokReq)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        var t = Uri.EscapeDataString(tok);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync("/api/stream/IluRBvnYMoY?tt=" + t)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("/api/img?u=bad&tt=" + t)).StatusCode); // past the gate: Tube's own validation
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/stream/IluRBvnYMoY?tt=nope")).StatusCode);
    }

    [Fact]
    public async Task Login_gives_a_cookie_that_opens_the_api()
    {
        var http = Gate(withUser: true);
        var wrong = await http.PostAsJsonAsync("/api/auth/login", new { name = "kai", pin = "9999" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        var ok = await http.PostAsJsonAsync("/api/auth/login", new { name = "kai", pin = "1234" });
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        var cookie = ok.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/prepare/IluRBvnYMoY");
        req.Headers.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task Cors_allows_the_device_header()
    {
        var http = Gate(withUser: true);
        var req = new HttpRequestMessage(HttpMethod.Options, "/api/info");
        req.Headers.Add("Origin", "file://");
        req.Headers.Add("Access-Control-Request-Method", "GET");
        req.Headers.Add("Access-Control-Request-Headers", "x-transit-device,range");
        var res = await http.SendAsync(req);
        Assert.Contains("x-transit-device", string.Join(",", res.Headers.GetValues("Access-Control-Allow-Headers")), StringComparison.OrdinalIgnoreCase);
    }
}
