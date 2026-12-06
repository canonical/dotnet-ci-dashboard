using System.Text.Json;
using Canonical.DotNet.Ci.Dashboard.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>Snap Store channel map (public API, no snapd socket) plus GitHub data for upstream and the snap repo.</summary>
public class SnapService(HttpClient store, GitHubClient gh, IMemoryCache cache, IOptions<DashboardOptions> options)
{
    static readonly JsonSerializerOptions StoreJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower,
    };

    public IReadOnlyList<SnapOptions> Snaps => options.Value.Snaps;

    public SnapOptions? Find(string? name) => Snaps.FirstOrDefault(s => s.Name == name);

    public async Task<SnapChannels> GetChannelsAsync(SnapOptions s) =>
        (await cache.GetOrCreateAsync($"snap:{s.Name}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = GitHubClient.Short;
            using var r = await store.GetAsync($"v2/snaps/info/{Uri.EscapeDataString(s.Name)}?fields=version,revision,created-at");
            if (!r.IsSuccessStatusCode)
                throw new HttpRequestException($"Snap Store returned {(int)r.StatusCode} for '{s.Name}'.");
            return PickChannels((await r.Content.ReadFromJsonAsync<StoreInfo>(StoreJson))!);
        }))!;

    /// <summary>latest/stable and latest/edge, preferring amd64, else the first architecture listed.</summary>
    public static SnapChannels PickChannels(StoreInfo info)
    {
        SnapRevision? Pick(string risk) => info.ChannelMap
            .Where(c => c.Channel.Track == "latest" && c.Channel.Risk == risk)
            .OrderBy(c => c.Channel.Architecture == "amd64" ? 0 : 1)
            .Select(c => new SnapRevision(c.Version, c.Revision, c.CreatedAt, c.Channel.Architecture))
            .FirstOrDefault();
        return new(Pick("stable"), Pick("edge"));
    }

    /// <summary>Release tag equals the store version, ignoring a leading 'v' on either side.</summary>
    public static bool IsPublishedRelease(string tag, string? storeVersion) =>
        storeVersion is { Length: > 0 } && tag.TrimStart('v') == storeVersion.TrimStart('v');

    /// <summary>Edge snaps are versioned with a short commit sha.</summary>
    public static bool IsPublishedCommit(string sha, string? edgeVersion) =>
        edgeVersion is { Length: >= 7 } && sha.StartsWith(edgeVersion, StringComparison.OrdinalIgnoreCase);

    public Task<List<Release>> GetReleasesAsync(SnapOptions s) =>
        gh.GetAsync<List<Release>>($"repos/{s.Upstream}/releases?per_page=10", GitHubClient.Short);

    public Task<List<GitCommit>> GetCommitsAsync(SnapOptions s) =>
        gh.GetAsync<List<GitCommit>>($"repos/{s.Upstream}/commits?sha={Uri.EscapeDataString(s.UpstreamBranch)}&per_page=10", GitHubClient.Short);

    public async Task<List<Workflow>> GetWorkflowsAsync(SnapOptions s) =>
        (await gh.GetAsync<WorkflowList>($"repos/{s.Repository}/actions/workflows", GitHubClient.Short)).Workflows;

    public async Task<List<WorkflowRun>> GetRunsAsync(SnapOptions s, long workflowId) =>
        (await gh.GetAsync<RunList>($"repos/{s.Repository}/actions/workflows/{workflowId}/runs?per_page=10", GitHubClient.Short)).WorkflowRuns;

    public async Task<List<WorkflowJob>> GetJobsAsync(SnapOptions s, long runId) =>
        (await gh.GetAsync<JobList>($"repos/{s.Repository}/actions/runs/{runId}/jobs?per_page=100", GitHubClient.Short)).Jobs;
}

public record StoreInfo(List<StoreChannelEntry> ChannelMap);
public record StoreChannelEntry(StoreChannel Channel, string Version, int Revision, DateTimeOffset CreatedAt);
public record StoreChannel(string Architecture, string Risk, string Track);
