using System.Text.Json;
using Canonical.DotNet.Ci.Dashboard.Models;

namespace Canonical.DotNet.Ci.Dashboard.Services;

public class SnapStoreService
{
    private readonly IHttpClientFactory _httpClientFactory;

    public SnapStoreService(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public async Task<SnapStoreInfo> GetSnapInfoAsync(string snapName)
    {
        try
        {
            var httpClient = _httpClientFactory.CreateClient("SnapStore");
            var response = await httpClient.GetAsync($"/v2/find?name={snapName}");
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var info = new SnapStoreInfo();

            if (root.TryGetProperty("result", out var results) && results.ValueKind == JsonValueKind.Array)
            {
                foreach (var snap in results.EnumerateArray())
                {
                    if (snap.TryGetProperty("name", out var name) && name.GetString() == snapName)
                    {
                        if (snap.TryGetProperty("channels", out var channels))
                        {
                            if (channels.TryGetProperty("latest/stable", out var stable))
                            {
                                if (stable.TryGetProperty("version", out var stableVersion))
                                {
                                    info.StableVersion = stableVersion.GetString() ?? string.Empty;
                                }
                            }

                            if (channels.TryGetProperty("latest/edge", out var edge))
                            {
                                if (edge.TryGetProperty("version", out var edgeVersion))
                                {
                                    info.EdgeVersion = edgeVersion.GetString() ?? string.Empty;
                                }
                            }
                        }
                        break;
                    }
                }
            }

            return info;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error fetching snap store info: {ex.Message}");
            return new SnapStoreInfo();
        }
    }
}
