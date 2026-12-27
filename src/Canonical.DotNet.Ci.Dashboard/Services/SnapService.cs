using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Canonical.DotNet.Ci.Dashboard.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>Snap Store channel map (public API, no snapd socket) plus GitHub data for upstream and the snap repo.</summary>
public partial class SnapService(HttpClient store, IHttpClientFactory httpFactory, GitHubClient gh, IMemoryCache cache, IOptions<DashboardOptions> options,
    TimeProvider? clock = null)
{
    static readonly string[] Risks = ["stable", "candidate", "beta", "edge"];

    internal static readonly JsonSerializerOptions StoreJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower,
    };

    public IReadOnlyList<SnapOptions> Snaps => options.Value.Snaps;

    public SnapOptions? Find(string? name) => Snaps.FirstOrDefault(s => s.Name == name);

    public ContentSnapsOptions? ContentSnaps => options.Value.ContentSnaps;

    /// <summary>Store channel map plus summary/license/publisher; null when the snap does not exist (404).</summary>
    public Task<SnapStoreView?> GetStoreAsync(string name) =>
        cache.GetOrFetchAsync($"snap:{name}", GitHubClient.Short, async () =>
        {
            using var r = await store.GetAsync($"v2/snaps/info/{Uri.EscapeDataString(name)}?fields=version,revision,created-at,summary,license,publisher");
            if (r.StatusCode == HttpStatusCode.NotFound) return null;
            if (!r.IsSuccessStatusCode)
                throw new HttpRequestException($"Snap Store returned {(int)r.StatusCode} for '{name}'.");
            var info = (await r.Content.ReadFromJsonAsync<StoreInfo>(StoreJson))!;
            return new SnapStoreView(info.Snap?.Summary, info.Snap?.License, info.Snap?.Publisher?.DisplayName, AllChannels(info), PickChannels(info));
        });

    /// <summary>Microsoft's buildinfo for a PowerShell stream (absolute URL from config, follows the aka.ms redirect).</summary>
    public Task<BuildInfo> GetBuildInfoAsync(string url) =>
        cache.GetOrFetchAsync($"buildinfo:{url}", GitHubClient.Short, async () =>
        {
            using var r = await httpFactory.CreateClient("public").GetAsync(url);
            if (!r.IsSuccessStatusCode)
                throw new HttpRequestException($"Buildinfo {url} returned {(int)r.StatusCode}.");
            return (await r.Content.ReadFromJsonAsync<BuildInfo>(JsonSerializerOptions.Web))!;
        });

    /// <summary>Each stream's channels, upstream buildinfo and latest run; a buildinfo failure only marks that stream.</summary>
    public async Task<List<StreamView>> GetStreamsAsync(SnapOptions s, IReadOnlyDictionary<string, WorkflowRun> runs)
    {
        var stores = new Dictionary<string, SnapStoreView>();
        foreach (var n in s.Streams.Select(x => x.Snap).Distinct())
            stores[n] = await GetStoreAsync(n) ?? throw new HttpRequestException($"Snap '{n}' is not in the Snap Store.");
        return [.. await Task.WhenAll(s.Streams.Select(async x =>
        {
            var ch = stores[x.Snap].Channels;
            SnapChannel? Pick(string risk) => ch.FirstOrDefault(c => c.Track == x.Track && c.Risk == risk);
            var run = runs.GetValueOrDefault($".github/workflows/{x.Workflow}");
            try { return new StreamView(x, Pick("stable"), Pick("edge"), await GetBuildInfoAsync(x.BuildInfo), null, run); }
            catch (Exception e) when (GitHubClient.IsSourceError(e)) { return new StreamView(x, Pick("stable"), Pick("edge"), null, e.Message, run); }
        }))];
    }

    /// <summary>Microsoft's official .NET support data (support phase and EOL date per channel).</summary>
    public const string ReleasesIndexUrl = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json";

    public Task<List<DotNetChannel>> GetReleasesIndexAsync() =>
        cache.GetOrFetchAsync("dotnet:releases-index", GitHubClient.Long, async () =>
        {
            using var r = await httpFactory.CreateClient("public").GetAsync(ReleasesIndexUrl);
            if (!r.IsSuccessStatusCode)
                throw new HttpRequestException($"Microsoft releases index returned {(int)r.StatusCode}.");
            return (await r.Content.ReadFromJsonAsync<DotNetReleasesIndex>(StoreJson))!.ReleasesIndex;
        });

    /// <summary>
    /// Versions from the repo's <c>snaps/{prefix}-{NN}</c> directories, support from Microsoft's index,
    /// workflow from the repo's <c>dotnet-{NN}.yaml</c>, store data per snap and the newest run per workflow.
    /// </summary>
    public async Task<ContentView> GetContentAsync(ContentSnapsOptions c)
    {
        var dirsTask = gh.GetAsync<List<RepoContent>>($"repos/{c.Repository}/contents/snaps", GitHubClient.Short);
        var indexTask = GetReleasesIndexAsync();
        var workflowsTask = gh.GetAsync<WorkflowList>($"repos/{c.Repository}/actions/workflows", GitHubClient.Short);
        await Task.WhenAll(dirsTask, indexTask, workflowsTask);

        var versions = ContentVersions(dirsTask.Result, indexTask.Result, workflowsTask.Result.Workflows);
        var names = c.Kinds.SelectMany(k => versions.Select(v => ContentSnapsOptions.SnapName(k, v))).ToList();
        var storeTask = Task.WhenAll(names.Select(GetStoreAsync));
        var runsTask = Task.WhenAll(versions.Where(v => v.Workflow is not null).Select(async v =>
            (v.Workflow!, (await gh.GetAsync<RunList>($"repos/{c.Repository}/actions/workflows/{v.Workflow}/runs?per_page=1", GitHubClient.Short)).WorkflowRuns.FirstOrDefault())));
        var views = await storeTask;
        var runs = await runsTask;
        return new(versions, names.Zip(views).ToDictionary(x => x.First, x => x.Second),
            runs.Where(x => x.Item2 is not null).ToDictionary(x => x.Item1, x => x.Item2!));
    }

    /// <summary>"dotnet-sdk-80" → 8.0, "dotnet-runtime-110" → 11.0; newest first. Versions missing from Microsoft's index count as supported.</summary>
    public static List<ContentVersion> ContentVersions(IEnumerable<RepoContent> dirs, IReadOnlyList<DotNetChannel> index, IEnumerable<Workflow> workflows) =>
        dirs.Where(d => d.Type == "dir").Select(d => ContentDirRegex().Match(d.Name)).Where(m => m.Success)
            .Select(m => m.Groups[1].Value).Distinct()
            .Select(nn =>
            {
                var version = $"{nn[..^1]}.{nn[^1]}";
                var ch = index.FirstOrDefault(i => i.ChannelVersion == version);
                var wf = workflows.Select(w => Path.GetFileName(w.Path)).FirstOrDefault(f => f == $"dotnet-{nn}.yaml" || f == $"dotnet-{nn}.yml");
                return new ContentVersion(version, ch?.SupportPhase != "eol", ch?.SupportPhase, ch?.EolDate, wf);
            })
            .OrderByDescending(v => Version.Parse(v.Version))
            .ToList();

    [GeneratedRegex(@"^[a-z-]+-(\d{2,3})$")]
    private static partial Regex ContentDirRegex();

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

    /// <summary>Open issues from the search API; if search fails (its rate limit is lower), the repo's open_issues_count, which includes PRs.</summary>
    public async Task<IssueCount> GetOpenIssuesAsync(string repo)
    {
        try { return new((await gh.GetAsync<SearchCount>($"search/issues?q=repo:{repo}+is:issue+is:open&per_page=1", GitHubClient.Long)).TotalCount, false); }
        catch (Exception e) when (GitHubClient.IsSourceError(e))
        {
            return new((await gh.GetAsync<RepoInfo>($"repos/{repo}", GitHubClient.Long)).OpenIssuesCount, true);
        }
    }

    /// <summary>Store, runs, releases and issues in parallel; releases or issues failing is a Warn signal, not a row error.</summary>
    /// <param name="includeIssues">False skips the repo request: no issue count and no Issues signal.</param>
    public async Task<SnapHealthView> GetHealthAsync(SnapOptions s, bool includeIssues = true)
    {
        var storeTask = GetStoreAsync(s.Name);
        var runsTask = GetLatestRunsAsync(s.Repository);
        var releasesTask = s.Upstream is "" || s.Streams.Count > 0 ? Task.FromResult(new List<Release>()) : GetReleasesAsync(s);
        var issuesTask = includeIssues ? GetOpenIssuesAsync(s.Repository) : null;

        var storeView = await storeTask ?? throw new HttpRequestException($"Snap '{s.Name}' is not in the Snap Store.");
        var runs = await runsTask;
        var streams = s.Streams.Count == 0 ? null : await GetStreamsAsync(s, runs);
        List<Release>? releases = null;
        IssueCount? issues = null;
        var extra = new List<SnapSignal>();
        try { releases = await releasesTask; }
        catch (Exception e) when (GitHubClient.IsSourceError(e)) { extra.Add(new("Upstream", Signal.Warn, $"Upstream unavailable: {e.Message}")); }
        try { issues = issuesTask is null ? null : await issuesTask; }
        catch (Exception e) when (GitHubClient.IsSourceError(e)) { extra.Add(new("Issues", Signal.Warn, $"Issue count unavailable: {e.Message}")); }

        var signals = SnapHealth.Evaluate(s, storeView, [.. runs.Values], releases, (clock ?? TimeProvider.System).GetUtcNow(), streams);
        return new(s, storeView, [.. signals, .. extra], issues, streams);
    }

    public async Task<List<Workflow>> GetWorkflowsAsync(SnapOptions s) =>
        (await gh.GetAsync<WorkflowList>($"repos/{s.Repository}/actions/workflows", GitHubClient.Short)).Workflows;

    // shortcut: the newest 100 runs (2 pages of 50); raise maxPages if older history is needed.
    public Task<List<WorkflowRun>> GetRunsAsync(SnapOptions s, long workflowId) =>
        gh.GetAllPagesAsync<RunList, WorkflowRun>($"repos/{s.Repository}/actions/workflows/{workflowId}/runs?per_page=50", GitHubClient.Short, maxPages: 2);

    public Task<List<WorkflowJob>> GetJobsAsync(SnapOptions s, long runId) =>
        gh.GetAllPagesAsync<JobList, WorkflowJob>($"repos/{s.Repository}/actions/runs/{runId}/jobs?per_page=100", GitHubClient.Short);
}

public record DotNetReleasesIndex(List<DotNetChannel> ReleasesIndex);
public record DotNetChannel(string ChannelVersion, string SupportPhase, string? EolDate, string? LatestRelease = null, DateOnly? LatestReleaseDate = null)
{
    /// <summary>
    /// The index has no notes URL; every GA entry in releases.json 8.0–11.0 uses this dotnet/core path.
    /// Previews use irregular paths, so they get the channel's folder.
    /// </summary>
    public string ReleaseNotesUrl => LatestRelease is { } r && !r.Contains('-')
        ? $"https://github.com/dotnet/core/blob/main/release-notes/{ChannelVersion}/{r}/{r}.md"
        : $"https://github.com/dotnet/core/tree/main/release-notes/{ChannelVersion}";
}
public record StoreInfo(List<StoreChannelEntry> ChannelMap, StoreSnap? Snap = null);
public record StoreSnap(string? Summary, string? License, StorePublisher? Publisher);
public record StorePublisher(string? DisplayName);
public record StoreChannelEntry(StoreChannel Channel, string Version, int Revision, DateTimeOffset CreatedAt);
public record StoreChannel(string Architecture, string Risk, string Track);
