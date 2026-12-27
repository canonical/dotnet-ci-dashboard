using System.Text.Json;
using Canonical.DotNet.Ci.Dashboard.Models;
using Canonical.DotNet.Ci.Dashboard.Services;
using System.Net;
using Microsoft.Extensions.Caching.Memory;

namespace Canonical.DotNet.Ci.Dashboard.Tests;

public class SnapServiceTests
{
    static readonly JsonSerializerOptions Kebab = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower };

    [Fact]
    public void Picks_amd64_stable_and_edge_from_fixture()
    {
        var info = JsonSerializer.Deserialize<StoreInfo>(Fixture.Text("snap-netcoredbg.json"), Kebab)!;

        var ch = SnapService.PickChannels(info);

        Assert.Equal(("3.2.0-1092", 14, "amd64"), (ch.Stable!.Version, ch.Stable.Revision, ch.Stable.Architecture));
        Assert.Equal(("9744e1f", 16), (ch.Edge!.Version, ch.Edge.Revision));
    }

    [Fact]
    public void Falls_back_to_first_architecture_and_null_when_absent()
    {
        var info = new StoreInfo([new(new StoreChannel("arm64", "stable", "latest"), "1.0", 3, DateTimeOffset.UnixEpoch)]);

        var ch = SnapService.PickChannels(info);

        Assert.Equal("arm64", ch.Stable!.Architecture);
        Assert.Null(ch.Edge);
    }

    [Theory]
    [InlineData("v2.2.1", "2.2.1", true)]
    [InlineData("2.2.1", "v2.2.1", true)]
    [InlineData("3.2.0-1092", "3.2.0-1092", true)]
    [InlineData("v2.2.1", "2.2.10", false)]
    [InlineData("v2.2.1", "", false)]
    [InlineData("v2.2.1", null, false)]
    public void Release_matches_store_version_ignoring_v(string tag, string? version, bool expected) =>
        Assert.Equal(expected, SnapService.IsPublishedRelease(tag, version));

    [Theory]
    [InlineData("9744e1f051866215611b8440c638042aa2aa2f72", "9744e1f", true)]
    [InlineData("0343d25578fea850d893cd9662c4fd58784304a8", "9744e1f", false)]
    [InlineData("9744e1f051866215611b8440c638042aa2aa2f72", "3.2.0-1092", false)]
    [InlineData("9744e1f051866215611b8440c638042aa2aa2f72", "97", false)] // too short to be a sha
    public void Commit_matches_edge_sha_prefix(string sha, string edge, bool expected) =>
        Assert.Equal(expected, SnapService.IsPublishedCommit(sha, edge));

    [Theory]
    [InlineData("9744e1f", "9744e1f")]
    [InlineData("git.fa072e0", "fa072e0")]
    [InlineData("0.1.2+git.4a99071", "4a99071")]
    [InlineData("7.7.0", null)]
    [InlineData(null, null)]
    public void Edge_sha_is_read_from_bare_and_git_versions(string? version, string? expected) =>
        Assert.Equal(expected, SnapService.EdgeSha(version));

    [Fact]
    public void Commit_matches_git_prefixed_edge_version() =>
        Assert.True(SnapService.IsPublishedCommit("fa072e0d1b2c3d4e5f60718293a4b5c6d7e8f901", "git.fa072e0"));

    [Fact]
    public void All_channels_are_ordered_latest_first_with_architectures()
    {
        var info = JsonSerializer.Deserialize<StoreInfo>(Fixture.Text("snap-powershell.json"), Kebab)!;

        var ch = SnapService.AllChannels(info);

        Assert.Equal(["latest/stable", "latest/edge", "lts/stable", "lts/edge"], ch.Select(c => c.Name));
        Assert.All(ch, c => Assert.Equal(["amd64", "arm64", "ppc64el", "s390x"], c.Architectures));
        Assert.Equal(("7.7.0", "7.4.22"), (ch[0].Version, ch[2].Version)); // amd64 preferred over the 7.6.9 ppc64el/s390x stable
        Assert.Equal(("PowerShell for every system!", "MIT", "Canonical"), (info.Snap!.Summary, info.Snap.License, info.Snap.Publisher!.DisplayName));
    }

    [Fact]
    public async Task Latest_runs_keep_one_non_pr_run_per_path_without_dynamic()
    {
        var handler = new FakeHandler(_ => FakeHandler.Json(Fixture.Text("snap-repo-runs.json")));
        var cache = new MemoryCache(new MemoryCacheOptions());
        var gh = new GitHubClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") }, cache);
        var svc = new SnapService(new HttpClient(), new FakeHttpFactory(handler), gh, cache, Microsoft.Extensions.Options.Options.Create(new DashboardOptions()));

        var runs = await svc.GetLatestRunsAsync("canonical/dotnet-content-snaps");

        Assert.Equal("/repos/canonical/dotnet-content-snaps/actions/runs?per_page=50&exclude_pull_requests=true", Assert.Single(handler.Requests));
        Assert.DoesNotContain(runs.Keys, k => k.StartsWith("dynamic/"));
        Assert.All(runs, kv => Assert.Equal(kv.Key, kv.Value.Path));
        Assert.All(runs.Values, r => Assert.NotEqual("pull_request", r.Event));
        Assert.Equal(42924440189, runs[".github/workflows/dotnet-110.yaml"].Id); // newest, a push after a failed dispatch
    }

    static SnapService Service(Func<HttpRequestMessage, HttpResponseMessage> github, Func<HttpRequestMessage, HttpResponseMessage>? store = null)
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        var gh = new GitHubClient(new HttpClient(new FakeHandler(github)) { BaseAddress = new Uri("https://api.github.com/") }, cache);
        var storeHandler = new FakeHandler(store ?? (_ => FakeHandler.Json(Fixture.Text("snap-netcoredbg.json"))));
        var st = new HttpClient(storeHandler) { BaseAddress = new Uri("https://api.snapcraft.io/") };
        return new SnapService(st, new FakeHttpFactory(storeHandler), gh, cache, Microsoft.Extensions.Options.Options.Create(new DashboardOptions()));
    }

    [Fact]
    public async Task Latest_runs_skip_every_pull_request_event()
    {
        const string json = """
            {"total_count":2,"workflow_runs":[
              {"id":2,"run_number":2,"run_attempt":1,"status":"completed","conclusion":"failure","event":"pull_request_target","head_sha":"b","html_url":"u","path":".github/workflows/ci.yaml","created_at":"2026-12-02T00:00:00Z","updated_at":"2026-12-02T00:00:00Z"},
              {"id":1,"run_number":1,"run_attempt":1,"status":"completed","conclusion":"success","event":"push","head_sha":"a","html_url":"u","path":".github/workflows/ci.yaml","created_at":"2026-12-01T00:00:00Z","updated_at":"2026-12-01T00:00:00Z"}]}
            """;

        var runs = await Service(_ => FakeHandler.Json(json)).GetLatestRunsAsync("o/r");

        Assert.Equal(1, runs[".github/workflows/ci.yaml"].Id);
    }

    static readonly SnapOptions Netcoredbg = new() { Name = "netcoredbg", Repository = "canonical/netcoredbg-snap", Upstream = "Samsung/netcoredbg" };

    static Func<HttpRequestMessage, HttpResponseMessage> GitHub(bool releasesOk, bool issuesOk) => r =>
    {
        var path = r.RequestUri!.AbsolutePath;
        var fail = FakeHandler.Json("""{"message":"boom"}""", HttpStatusCode.InternalServerError);
        return path.EndsWith("/actions/runs") ? FakeHandler.Json(Fixture.Text("snap-repo-runs.json"))
            : path.EndsWith("/releases") ? (releasesOk ? FakeHandler.Json(Fixture.Text("netcoredbg-releases.json")) : fail)
            : path == "/search/issues" ? (issuesOk ? FakeHandler.Json(Fixture.Text("search-issues.json")) : fail)
            : issuesOk ? FakeHandler.Json(Fixture.Text("repo.json")) : fail;
    };

    [Fact]
    public async Task Health_turns_failing_releases_into_a_warn_signal()
    {
        var h = await Service(GitHub(releasesOk: false, issuesOk: true)).GetHealthAsync(Netcoredbg);

        var upstream = Assert.Single(h.Signals, s => s.Name == "Upstream");
        Assert.Equal(Signal.Warn, upstream.Level);
        Assert.StartsWith("Upstream unavailable", upstream.Detail);
        Assert.Equal(new IssueCount(1, false), h.OpenIssues); // search total_count, issues only
        Assert.Contains(h.Signals, s => s.Name == "Build");
    }

    [Fact]
    public async Task Health_turns_failing_issue_count_into_a_warn_signal()
    {
        var h = await Service(GitHub(releasesOk: true, issuesOk: false)).GetHealthAsync(Netcoredbg);

        Assert.Null(h.OpenIssues);
        Assert.Equal(Signal.Warn, Assert.Single(h.Signals, s => s.Name == "Issues").Level);
        Assert.Equal(Signal.Ok, Assert.Single(h.Signals, s => s.Name == "Upstream").Level);
    }

    [Fact]
    public async Task Issue_count_falls_back_to_repo_count_with_prs_when_search_fails()
    {
        var gh = GitHub(releasesOk: true, issuesOk: true);
        var svc = Service(r => r.RequestUri!.AbsolutePath == "/search/issues"
            ? FakeHandler.Json("""{"message":"boom"}""", HttpStatusCode.Forbidden) : gh(r));

        var c = await svc.GetOpenIssuesAsync("canonical/netcoredbg-snap");

        Assert.Equal(new IssueCount(2, true), c); // repo.json open_issues_count
        Assert.Equal("2 issues + PRs", c.ToString());
        Assert.Equal("1", new IssueCount(1, false).ToString());
    }

    [Fact]
    public async Task Health_without_issues_skips_the_repo_request()
    {
        var h = await Service(GitHub(releasesOk: true, issuesOk: false)).GetHealthAsync(Netcoredbg, includeIssues: false);

        Assert.Null(h.OpenIssues);
        Assert.DoesNotContain(h.Signals, s => s.Name == "Issues");
        Assert.Equal(Signal.Ok, Assert.Single(h.Signals, s => s.Name == "Upstream").Level);
    }

    [Fact]
    public void Content_versions_come_from_repo_dirs_microsoft_index_and_workflows()
    {
        var dirs = JsonSerializer.Deserialize<List<RepoContent>>(Fixture.Text("content-snaps-dirs.json"), JsonSerializerOptions.Web)!;
        var index = JsonSerializer.Deserialize<DotNetReleasesIndex>(Fixture.Text("dotnet-releases-index.json"), Kebab)!.ReleasesIndex;
        var workflows = JsonSerializer.Deserialize<WorkflowList>(Fixture.Text("content-snaps-workflows.json"), JsonSerializerOptions.Web)!.Workflows;

        var v = SnapService.ContentVersions([.. dirs, new("README.md", "file")], index, workflows);

        Assert.Equal(["11.0", "10.0", "9.0", "8.0", "7.0", "6.0"], v.Select(x => x.Version));
        Assert.Equal(["11.0", "10.0"], v.Where(x => x.Supported).Select(x => x.Version)); // 8.0 and 9.0 went EOL 2026-11-10
        Assert.Equal(("eol", "2026-11-10", "dotnet-80.yaml"), (v[3].SupportPhase, v[3].EolDate, v[3].Workflow));
        Assert.True(SnapService.ContentVersions([new("dotnet-sdk-120", "dir")], index, [])[0] is { Supported: true, SupportPhase: null, Workflow: null });
    }

    [Fact]
    public async Task Jobs_are_read_from_every_page()
    {
        var page1 = $$"""{"total_count":101,"jobs":[{{string.Join(",", Enumerable.Range(1, 100).Select(i => $$"""{"id":{{i}},"run_attempt":1,"name":"j","status":"completed","html_url":"u"}"""))}}]}""";
        const string page2 = """{"total_count":101,"jobs":[{"id":101,"run_attempt":1,"name":"j","status":"completed","html_url":"u"}]}""";
        var svc = Service(r => FakeHandler.Json(r.RequestUri!.Query.EndsWith("&page=1") ? page1 : page2));

        var jobs = await svc.GetJobsAsync(Netcoredbg, 7);

        Assert.Equal(Enumerable.Range(1, 101).Select(i => (long)i), jobs.Select(j => j.Id));
    }

    [Fact]
    public async Task Runs_are_read_from_every_page()
    {
        static string Run(int i) => $$"""{"id":{{i}},"run_number":{{i}},"run_attempt":1,"status":"completed","conclusion":"success","event":"push","head_sha":"a","html_url":"u","created_at":"2026-12-01T00:00:00Z","updated_at":"2026-12-01T00:00:00Z"}""";
        var handler = new List<string>();
        var svc = Service(r =>
        {
            lock (handler) handler.Add(r.RequestUri!.PathAndQuery);
            var first = r.RequestUri!.Query.EndsWith("&page=1");
            return FakeHandler.Json($$"""{"total_count":60,"workflow_runs":[{{string.Join(",", (first ? Enumerable.Range(1, 50) : Enumerable.Range(51, 10)).Select(Run))}}]}""");
        });

        var runs = await svc.GetRunsAsync(Netcoredbg, 9);

        Assert.Equal(Enumerable.Range(1, 60).Select(i => (long)i), runs.Select(r => r.Id));
        Assert.Equal(["/repos/canonical/netcoredbg-snap/actions/workflows/9/runs?per_page=50&page=1", "/repos/canonical/netcoredbg-snap/actions/workflows/9/runs?per_page=50&page=2"], handler);
    }
}
