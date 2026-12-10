using System.Net;
using System.Text.Json;
using Canonical.DotNet.Ci.Dashboard.Models;
using Microsoft.Extensions.Caching.Memory;

namespace Canonical.DotNet.Ci.Dashboard.Services;

public class GitHubException(string message) : Exception(message);

public class GitHubClient(HttpClient http, IMemoryCache cache)
{
    public static readonly TimeSpan Short = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Long = TimeSpan.FromHours(24);

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <param name="cacheTag">Extra cache-key part, e.g. a run's updated_at so a re-run invalidates 24h entries.</param>
    public async Task<T> GetAsync<T>(string path, TimeSpan ttl, string? cacheTag = null)
    {
        var key = $"gh:{path}#{cacheTag}";
        if (cache.TryGetValue(key, out T? hit)) return hit!;

        using var response = await http.GetAsync(path);
        if (!response.IsSuccessStatusCode) throw ToException(response, path);
        var value = await response.Content.ReadFromJsonAsync<T>(Json)
            ?? throw new GitHubException($"GitHub returned an empty body for {StripQuery(path)}.");
        cache.Set(key, value, ttl);
        return value;
    }

    /// <summary>Follows <c>page=</c> until <c>total_count</c> items are read (max 10 pages).</summary>
    public async Task<List<T>> GetAllPagesAsync<TPage, T>(string path, TimeSpan ttl, string? cacheTag = null)
        where TPage : IPaged<T>
    {
        var all = new List<T>();
        var sep = path.Contains('?') ? '&' : '?';
        for (var page = 1; page <= 10; page++)
        {
            var p = await GetAsync<TPage>($"{path}{sep}page={page}", ttl, cacheTag);
            all.AddRange(p.Items);
            if (p.Items.Count == 0 || all.Count >= p.TotalCount) break;
        }
        return all;
    }

    /// <summary>Failures of an upstream data source that a page shows as a notice instead of crashing.</summary>
    public static bool IsSourceError(Exception e) =>
        e is GitHubException or HttpRequestException or TaskCanceledException or JsonException;

    static GitHubException ToException(HttpResponseMessage r, string path)
    {
        var limited = r.StatusCode == HttpStatusCode.TooManyRequests
            || (r.StatusCode == HttpStatusCode.Forbidden && Header(r, "x-ratelimit-remaining") == "0");
        if (limited)
        {
            var until = long.TryParse(Header(r, "x-ratelimit-reset"), out var s)
                ? $" until {DateTimeOffset.FromUnixTimeSeconds(s):HH:mm} UTC" : "";
            return new($"GitHub API rate limited{until}; set GitHub__Token to raise the limit.");
        }
        if (r.StatusCode == HttpStatusCode.NotFound)
            return new($"GitHub returned 404 for {StripQuery(path)}: check the repository and workflow names in the Dashboard config.");
        return new($"GitHub returned {(int)r.StatusCode} {r.ReasonPhrase} for {StripQuery(path)}.");
    }

    static string? Header(HttpResponseMessage r, string name) =>
        r.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;

    static string StripQuery(string path) => path.Split('?')[0];
}
