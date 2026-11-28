using System.Net;
using System.Text;
using System.Web;

namespace Tube.Server.Tests;

/// <summary>A clock the tests move by hand.</summary>
sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now = start;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Answers HTTP calls from a function and records every request (no network).</summary>
sealed class FakeHttp(Func<FakeHttp.Req, Task<(HttpStatusCode, string)>> answer) : HttpMessageHandler
{
    public FakeHttp(Func<Req, (HttpStatusCode, string)> answer) : this(r => Task.FromResult(answer(r))) { }

    public sealed record Req(string Method, Uri Uri, Dictionary<string, string> Headers, string Body)
    {
        public string Url => Uri.ToString();
        public string Path => Uri.AbsolutePath;
        public string Query(string name) => HttpUtility.ParseQueryString(Uri.Query)[name] ?? "";
        public string Form(string name) => HttpUtility.ParseQueryString(Body)[name] ?? "";
        public string Bearer => Headers.TryGetValue("Authorization", out var a) && a.StartsWith("Bearer ") ? a["Bearer ".Length..] : "";
    }

    public readonly List<Req> Requests = [];

    public List<Req> To(string pathPart)
    {
        lock (Requests) return Requests.Where(r => r.Url.Contains(pathPart)).ToList();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        var req = new Req(request.Method.Method, request.RequestUri!, headers, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
        lock (Requests) Requests.Add(req);
        var (status, body) = await answer(req);
        return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}

/// <summary>A temp TUBE_DATA folder.</summary>
sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("tube-data-").FullName;
    public string GoogleJson => System.IO.Path.Combine(Path, "google.json");

    /// <summary>Writes a stored sign-in, as a previous run would have left it.</summary>
    public void SignedIn(string refresh = "1//refresh-secret", string? name = "Lucas Music", bool expired = false) =>
        File.WriteAllText(GoogleJson, "{\"refreshToken\":\"" + refresh + "\",\"name\":" + (name is null ? "null" : "\"" + name + "\"") + ",\"expired\":" + (expired ? "true" : "false") + "}");

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch (IOException) { /* temp */ }
    }
}
