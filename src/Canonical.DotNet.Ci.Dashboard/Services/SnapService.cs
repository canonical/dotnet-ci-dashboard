using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Canonical.DotNet.Ci.Dashboard.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>Snap Store channel map (public API, no snapd socket) plus GitHub data for upstream and the snap repo.</summary>
public partial class SnapService(HttpClient store, GitHubClient gh, IMemoryCache cache, IOptions<DashboardOptions> options)
{
    static readonly string[] Risks = ["stable", "candidate", "beta", "edge"];

    static readonly JsonSerializerOptions StoreJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower,
    };

    public IReadOnlyList<SnapOptions> Snaps => options.Value.Snaps;

    public SnapOptions? Find(string? name) => Snaps.FirstOrDefault(s => s.Name == name);

    public ContentSnapsOptions? ContentSnaps => options.Value.ContentSnaps;

    /// <summary>Store channel map plus summary/license/publisher; null when the snap does not exist (404).</summary>
    public Task<SnapStoreView?> GetStoreAsync(string name) =>
        cache.GetOrCreateAsync($"snap:{name}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = GitHubClient.Short;
            using var r = await store.GetAsync($"v2/snaps/info/{Uri.EscapeDataString(name)}?fields=version,revision,created-at,summary,license,publisher");
            if (r.StatusCode == HttpStatusCode.NotFound) return null;
            if (!r.IsSuccessStatusCode)
                throw new HttpRequestException($"Snap Store returned {(int)r.StatusCode} for '{name}'.");
            var info = (await r.Content.ReadFromJsonAsync<StoreInfo>(StoreJson))!;
            return new SnapStoreView(info.Snap?.Summary, info.Snap?.License, info.Snap?.Publisher?.DisplayName, AllChannels(info), PickChannels(info));
        });

    /// <summary>Store views of every content snap, keyed by snap name; null values are snaps that do not exist.</summary>
    public async Task<Dictionary<string, SnapStoreView?>> GetContentStoreAsync(ContentSnapsOptions c)
    {
        var names = c.Kinds.SelectMany(k => c.Versions.Select(v => ContentSnapsOptions.SnapName(k, v))).ToList();
        var views = await Task.WhenAll(names.Select(GetStoreAsync));
        return names.Zip(views).ToDictionary(x => x.First, x => x.Second);
    }

    /// <summary>One entry per (track, risk), preferring amd64; latest track first, risks stable → edge.</summary>
    public static IReadOnlyList<SnapChannel> AllChannels(StoreInfo info) => info.ChannelMap
        .GroupBy(c => (c.Channel.Track, c.Channel.Risk))
        .Select(g =>
        {
            var c = g.OrderBy(x => x.Channel.Architecture == "amd64" ? 0 : 1).First();
            return new SnapChannel(g.Key.Track, g.Key.Risk, c.Version, c.Revision, c.CreatedAt, g.Select(x => x.Channel.Architecture).ToList());
        })
        .OrderBy(c => c.Track != "latest").ThenBy(c => c.Track, StringComparer.Ordinal)
        .ThenBy(c => Array.IndexOf(Risks, c.Risk) is var i and >= 0 ? i : Risks.Length)
        .ToList();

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

    /// <summary>The commit sha in an edge version: <c>9744e1f</c>, <c>git.fa072e0</c> or <c>0.1.2+git.4a99071</c>; null for semver.</summary>
    public static string? EdgeSha(string? version) =>
        version is null ? null : EdgeShaRegex().Match(version) is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex(@"(?:^|git\.)([0-9a-f]{7,40})$")]
    private static partial Regex EdgeShaRegex();

    public static bool IsPublishedCommit(string sha, string? edgeVersion) =>
        EdgeSha(edgeVersion) is { } edge && sha.StartsWith(edge, StringComparison.OrdinalIgnoreCase);

    public Task<List<Release>> GetReleasesAsync(SnapOptions s) =>
        gh.GetAsync<List<Release>>($"repos/{s.Upstream}/releases?per_page=10", GitHubClient.Short);

    public Task<List<GitCommit>> GetCommitsAsync(SnapOptions s) =>
        gh.GetAsync<List<GitCommit>>($"repos/{s.Upstream}/commits?sha={Uri.EscapeDataString(s.UpstreamBranch)}&per_page=10", GitHubClient.Short);

    /// <summary>Newest non-PR (no pull_request* event) run per workflow path, skipping GitHub's <c>dynamic/*</c> workflows.</summary>
    // shortcut: only the last 50 runs of the repo, so a rarely run workflow can drop out; page further if that happens.
    public async Task<Dictionary<string, WorkflowRun>> GetLatestRunsAsync(string repo) =>
        (await gh.GetAsync<RunList>($"repos/{repo}/actions/runs?per_page=50&exclude_pull_requests=true", GitHubClient.Short)).WorkflowRuns
            .Where(r => r.Path is { } p && !p.StartsWith("dynamic/") && !r.Event.StartsWith("pull_request"))
            .GroupBy(r => r.Path!)
            .ToDictionary(g => g.Key, g => g.MaxBy(r => r.CreatedAt)!);

    /// <summary>GitHub's open_issues_count, which includes open pull requests.</summary>
    public async Task<int> GetOpenIssuesAsync(string repo) =>
        (await gh.GetAsync<RepoInfo>($"repos/{repo}", GitHubClient.Long)).OpenIssuesCount;

    /// <summary>Store, runs, releases and issues in parallel; releases or issues failing is a Warn signal, not a row error.</summary>
    public async Task<SnapHealthView> GetHealthAsync(SnapOptions s)
    {
        var storeTask = GetStoreAsync(s.Name);
        var runsTask = GetLatestRunsAsync(s.Repository);
        var releasesTask = s.Upstream is "" ? Task.FromResult(new List<Release>()) : GetReleasesAsync(s);
        var issuesTask = GetOpenIssuesAsync(s.Repository);

        var storeView = await storeTask ?? throw new HttpRequestException($"Snap '{s.Name}' is not in the Snap Store.");
        var runs = await runsTask;
        List<Release>? releases = null;
        int? issues = null;
        var extra = new List<SnapSignal>();
        try { releases = await releasesTask; }
        catch (Exception e) when (GitHubClient.IsSourceError(e)) { extra.Add(new("Upstream", Signal.Warn, $"Upstream unavailable: {e.Message}")); }
        try { issues = await issuesTask; }
        catch (Exception e) when (GitHubClient.IsSourceError(e)) { extra.Add(new("Issues", Signal.Warn, $"Issue count unavailable: {e.Message}")); }

        var signals = SnapHealth.Evaluate(s, storeView, [.. runs.Values], releases, DateTimeOffset.UtcNow);
        return new(s, storeView, [.. signals, .. extra], issues);
    }

    public async Task<List<Workflow>> GetWorkflowsAsync(SnapOptions s) =>
        (await gh.GetAsync<WorkflowList>($"repos/{s.Repository}/actions/workflows", GitHubClient.Short)).Workflows;

    public async Task<List<WorkflowRun>> GetRunsAsync(SnapOptions s, long workflowId) =>
        (await gh.GetAsync<RunList>($"repos/{s.Repository}/actions/workflows/{workflowId}/runs?per_page=10", GitHubClient.Short)).WorkflowRuns;

    public async Task<List<WorkflowJob>> GetJobsAsync(SnapOptions s, long runId) =>
        (await gh.GetAsync<JobList>($"repos/{s.Repository}/actions/runs/{runId}/jobs?per_page=100", GitHubClient.Short)).Jobs;
}

public record StoreInfo(List<StoreChannelEntry> ChannelMap, StoreSnap? Snap = null);
public record StoreSnap(string? Summary, string? License, StorePublisher? Publisher);
public record StorePublisher(string? DisplayName);
public record StoreChannelEntry(StoreChannel Channel, string Version, int Revision, DateTimeOffset CreatedAt);
public record StoreChannel(string Architecture, string Risk, string Track);
