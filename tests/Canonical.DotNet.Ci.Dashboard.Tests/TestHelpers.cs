using System.Net;
using System.Text.Json;
using Canonical.DotNet.Ci.Dashboard.Services;

namespace Canonical.DotNet.Ci.Dashboard.Tests;

static class Fixture
{
    public static string Path(string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
    public static string Text(string name) => File.ReadAllText(Path(name));
    public static T Load<T>(string name) => JsonSerializer.Deserialize<T>(Text(name), GitHubClient.Json)!;
    public static UbuntuReleases Ubuntu => new(Path("ubuntu.csv"));
    /// <summary>The fixtures' "today": jammy … tenacious are supported in ubuntu.csv, questing is not.</summary>
    public static readonly TimeProvider Clock = new FixedTime(new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero));
}

class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>Answers every request with <paramref name="respond"/> and records the URLs asked for.</summary>
class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<string> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        lock (Requests) Requests.Add(request.RequestUri!.PathAndQuery);
        return Task.FromResult(respond(request));
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
}

/// <summary>Hands out clients on one handler, for services that ask the factory for a named client.</summary>
class FakeHttpFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}
