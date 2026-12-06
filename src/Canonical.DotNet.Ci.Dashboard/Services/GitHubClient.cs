using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>Cached GET access to the GitHub REST API. Auth and headers are set up in Program.cs.</summary>
public class GitHubClient(HttpClient http, IMemoryCache cache)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    // shortcut: per-process cache with a fixed TTL; switch to ETag conditional requests if rate limits still bite.
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    public async Task<T> GetAsync<T>(string url) =>
        (await cache.GetOrCreateAsync("gh:" + url, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = Ttl;
            return await http.GetFromJsonAsync<T>(url, Json);
        }))!;
}
