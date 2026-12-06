using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace Canonical.DotNet.Ci.Dashboard.Services;

public record SnapStoreInfo(string? StableVersion, string? EdgeVersion);

/// <summary>Published versions from the public Snap Store API (no snapd needed).</summary>
public class SnapStoreService(HttpClient http, IMemoryCache cache, ILogger<SnapStoreService> logger)
{
    public async Task<SnapStoreInfo> GetSnapInfoAsync(string snapName) =>
        (await cache.GetOrCreateAsync("snap:" + snapName, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
            try
            {
                return Parse(await http.GetStringAsync($"v2/snaps/info/{Uri.EscapeDataString(snapName)}?fields=version"));
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error fetching Snap Store info for {Snap}", snapName);
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);
                return new SnapStoreInfo(null, null);
            }
        }))!;

    /// <summary>Picks the latest/stable and latest/edge versions, preferring amd64.</summary>
    public static SnapStoreInfo Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var channels = doc.RootElement.GetProperty("channel-map").EnumerateArray()
            .Select(c => (Channel: c.GetProperty("channel"), Version: c.GetProperty("version").GetString()))
            .Where(c => c.Channel.GetProperty("track").GetString() == "latest")
            .OrderBy(c => c.Channel.GetProperty("architecture").GetString() == "amd64" ? 0 : 1)
            .ToList();
        string? Version(string risk) =>
            channels.FirstOrDefault(c => c.Channel.GetProperty("risk").GetString() == risk).Version;
        return new SnapStoreInfo(Version("stable"), Version("edge"));
    }
}
