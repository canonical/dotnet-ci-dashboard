using System.Net;
using System.Text.RegularExpressions;
using Canonical.DotNet.Ci.Dashboard.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Tests;

/// <summary>The real app with GitHub and the Snap Store replaced by fixture-serving fakes.</summary>
public class DashboardFactory : WebApplicationFactory<Program>
{
    public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; init; } = FromFixtures;
    public Dictionary<string, string?> Settings { get; init; } = [];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(Settings));
        builder.ConfigureTestServices(s =>
        {
            var r = Respond;
            s.AddHttpClient<GitHubClient>().ConfigurePrimaryHttpMessageHandler(() => new FakeHandler(r));
            s.AddHttpClient<SnapService>().ConfigurePrimaryHttpMessageHandler(() => new FakeHandler(r));
            s.AddSingleton(Fixture.Ubuntu);
        });
    }

    public static HttpResponseMessage FromFixtures(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        var jobs = Regex.Match(path, @"/actions/runs/(\d+)/jobs$");
        var file =
            path.EndsWith("/workflows/dotnet-packages-daily.yml/runs") ? "packages-runs.json"
            : path.EndsWith("/workflows/dotnet-daily.yml/runs") ? "vmr-runs.json"
            : path.EndsWith("/workflows/generate-releases-file.yaml/runs") ? "release-file-generator-runs.json"
            : path.EndsWith("/runs/25355560842/jobs") ? "vmr-jobs.json"
            : jobs.Success ? $"packages-jobs-{jobs.Groups[1].Value}.json"
            : path.EndsWith("/runs/47249919690/artifacts") ? "packages-artifacts.json"
            : path.EndsWith("/artifacts") ? "vmr-artifacts.json"
            : path == "/v2/snaps/info/powershell" ? "snap-powershell.json"
            : path == "/v2/snaps/info/powershell-preview" ? "snap-powershell-preview.json"
            : path.StartsWith("/pwsh-buildinfo-") ? $"{path[1..]}.json"
            : path == "/v2/snaps/info/dotnet-sdk-70" ? null // does not exist in the store
            : path.StartsWith("/v2/snaps/info/") ? "snap-netcoredbg.json"
            : path == "/dotnet/release-metadata/releases-index.json" ? "dotnet-releases-index.json"
            : path == "/repos/canonical/dotnet-content-snaps/contents/snaps" ? "content-snaps-dirs.json"
            : path == "/repos/canonical/dotnet-content-snaps/actions/workflows" ? "content-snaps-workflows.json"
            : Regex.IsMatch(path, "/dotnet-content-snaps/actions/workflows/dotnet-\\d+\\.yaml/runs$") ? "content-dotnet-60-runs.json"
            : path == "/repos/canonical/powershell-snaps/actions/runs" ? "powershell-repo-runs.json"
            : path.EndsWith("/actions/runs") ? "snap-repo-runs.json"
            : Regex.IsMatch(path, "^/repos/[^/]+/[^/]+$") ? "repo.json"
            : path.EndsWith("/releases") ? "netcoredbg-releases.json"
            : path.EndsWith("/commits") ? "netcoredbg-commits.json"
            : null;
        return file is not null && File.Exists(Fixture.Path(file))
            ? FakeHandler.Json(Fixture.Text(file))
            : FakeHandler.Json("""{"message":"Not Found"}""", HttpStatusCode.NotFound);
    }
}

public class PagesSmokeTests : IClassFixture<DashboardFactory>
{
    readonly DashboardFactory factory;

    public PagesSmokeTests(DashboardFactory factory) => this.factory = factory;

    [Fact]
    public async Task Healthz_is_ok()
    {
        var r = await factory.CreateClient().GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/pipelines/packages")]
    [InlineData("/pipelines/vmr")]
    [InlineData("/pipelines/vmr/history")]
    [InlineData("/pipelines/packages/history")]
    [InlineData("/pipelines/release-file-generator")]
    [InlineData("/pipelines/release-file-generator/history")]
    [InlineData("/snaps/netcoredbg")]
    [InlineData("/snaps/powershell")]
    [InlineData("/snaps/content")]
    public async Task Pages_render_with_vanilla_and_status_labels(string url)
    {
        var r = await factory.CreateClient().GetAsync(url);
        var html = await r.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("vanilla_framework_version_4.55.0", html);
        Assert.Contains("p-status-label", html);
        Assert.DoesNotContain("p-notification--negative", html);
    }

    [Fact]
    public async Task Pipeline_page_shows_matrix_artifacts_and_attempts_panel()
    {
        var client = factory.CreateClient();

        var latest = await client.GetStringAsync("/pipelines/packages");
        Assert.Contains("Artifact (1.3 GB)", latest); // dotnet10-noble-deb-packages
        Assert.Contains("Blocked", latest);

        var retried = await client.GetStringAsync("/pipelines/packages?run=46793412136");
        Assert.Contains("2 attempts", retried);
        Assert.DoesNotContain("l-aside", retried);

        var panel = await client.GetStringAsync("/pipelines/packages?run=46793412136&cell=11-resolute");
        Assert.Contains("class=\"l-aside\"", panel);
        Assert.Contains(".NET 11 on resolute: attempts", panel);

        var bogus = await client.GetStringAsync("/pipelines/packages?run=46793412136&cell=../../etc");
        Assert.DoesNotContain("l-aside", bogus);
    }

    [Fact]
    public async Task Snap_page_marks_store_versions()
    {
        var html = await factory.CreateClient().GetStringAsync("/snaps/netcoredbg");
        Assert.Equal(2, Regex.Matches(html, "In store").Count); // 3.2.0-1092 release and 9744e1f commit
        Assert.Contains("Up to date", html);
    }

    [Fact]
    public async Task Snaps_overview_shows_signal_chips_and_content_row()
    {
        var r = await factory.CreateClient().GetAsync("/snaps");
        var html = await r.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("p-chip", html);
        Assert.Contains("<strong>Content snaps</strong>", html);
        Assert.Contains("<div>LTS: 7.4.22</div>", html);
        Assert.Contains("<div>Preview: 7.7.0-rc.1</div>", html);
        Assert.DoesNotContain("PowerShell Preview", html); // one row and one sidebar entry for all PowerShell streams
        Assert.Contains("href=\"snaps\" aria-current=\"page\"", html);
        Assert.DoesNotContain("p-notification--negative", html);
    }

    [Fact]
    public async Task Content_page_lists_supported_and_eol_with_missing_snaps_as_dash()
    {
        var html = await factory.CreateClient().GetStringAsync("/snaps/content");
        Assert.Contains("Previously provided", html);
        Assert.Contains("dotnet-sdk-80", html);
        Assert.Contains("<span title=\"dotnet-sdk-70 is not provided\">—</span>", html);

        var eol = html[html.IndexOf("Previously provided")..];
        foreach (var v in new[] { "8.0", "9.0", "7.0", "6.0" }) Assert.Contains($"<strong>{v}</strong>", eol); // from Microsoft's index
        Assert.DoesNotContain("<strong>10.0</strong>", eol);
        Assert.Contains("EOL 2026-11-10", eol);
        // EOL versions still link their workflow's newest run (a pull_request run on GitHub), not "—".
        Assert.Contains("href=\"https://github.com/canonical/dotnet-content-snaps/actions/runs/42683025775\"", eol);
        Assert.Contains("actions/workflows/dotnet-60.yaml", eol);
        Assert.Contains("Passed", eol);
    }

    [Fact]
    public async Task Snap_page_lists_all_channels_and_hides_upstream_cards_without_upstream()
    {
        var client = factory.CreateClient();
        var ps = await client.GetStringAsync("/snaps/powershell");
        Assert.Contains("Release streams", ps);
        Assert.Contains("lts/*", ps);
        Assert.Contains("powershell-preview", ps);
        Assert.Contains("v7.7.0-rc.1", ps); // preview compared with the preview buildinfo, not the newest stable release
        Assert.DoesNotContain("Behind upstream", ps);
        Assert.Contains("Pending promotion", ps); // lts/stable 7.4.22 vs lts/edge 7.6.10
        Assert.Contains("PowerShell for every system!", ps);
        Assert.DoesNotContain("Upstream releases", ps);
        Assert.DoesNotContain("Upstream commits", ps);

        var r = await client.GetAsync("/snaps/dotnet");
        var dotnet = await r.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("Channels", dotnet);
        Assert.DoesNotContain("Upstream releases", dotnet);
        Assert.DoesNotContain("Upstream <a", dotnet);
        Assert.DoesNotContain("p-notification--negative", dotnet);
    }

    [Fact]
    public async Task Sidebar_groups_pipelines_and_snaps()
    {
        var html = await factory.CreateClient().GetStringAsync("/");
        var nav = html[html.IndexOf("aria-label=\"Dashboards\"")..html.IndexOf("</nav>")];
        int At(string s) { var i = nav.IndexOf(s); Assert.True(i >= 0, s); return i; }

        var overview = At("href=\"./\" aria-current=\"page\"");
        var pipelines = At(">Pipelines</h3>");
        var packages = At("href=\"pipelines/packages\"");
        var vmr = At("href=\"pipelines/vmr\"");
        var generator = At("href=\"pipelines/release-file-generator\"");
        var snaps = At(">Snaps</h3>");
        var allSnaps = At("href=\"snaps\"");
        var content = At("href=\"snaps/content\"");
        Assert.True(overview < pipelines && pipelines < packages && packages < vmr && vmr < generator
            && generator < snaps && snaps < allSnaps && allSnaps < content);
        Assert.DoesNotContain("p-side-navigation--icons", nav);
        Assert.DoesNotContain("p-side-navigation__icon", nav);

        var page = await factory.CreateClient().GetStringAsync("/pipelines/release-file-generator/history");
        Assert.Contains("href=\"pipelines/release-file-generator\" aria-current=\"page\"", page);
        Assert.Contains("href=\"pipelines/packages\" aria-current=\"false\"", page);
    }

    [Fact]
    public async Task Stageless_pipeline_shows_runs_without_matrix_ui()
    {
        // Any job or artifact request for this repo fails, so a notice would show if one were made.
        using var strict = new DashboardFactory { Respond = r =>
            r.RequestUri!.AbsolutePath.Contains("/dotnet-release-file-generator/") && !r.RequestUri.AbsolutePath.EndsWith("/runs")
                ? FakeHandler.Json("""{"message":"boom"}""", HttpStatusCode.InternalServerError)
                : DashboardFactory.FromFixtures(r) };
        var client = strict.CreateClient();

        var latest = await client.GetStringAsync("/pipelines/release-file-generator");
        var older = await client.GetStringAsync("/pipelines/release-file-generator?run=26100000001");
        var history = await client.GetStringAsync("/pipelines/release-file-generator/history");

        Assert.Contains("aria-label=\"Run summary\"", latest);
        Assert.Contains("#42", latest);
        Assert.Contains("href=\"pipelines/release-file-generator?run=26100000001\"", latest);
        Assert.Contains("href=\"pipelines/release-file-generator?run=26100000001\" aria-current=\"true\"", older);
        Assert.Contains("canonical/dotnet-release-file-generator/actions/runs/26100000001", older);
        Assert.Contains("href=\"pipelines/release-file-generator?run=26100000002\">#42</a>", history);
        Assert.Contains("href=\"pipelines/release-file-generator?run=26100000001\">#41</a>", history);
        Assert.Contains("workflow_dispatch", history);
        foreach (var html in new[] { latest, older, history })
        {
            Assert.Contains("p-status-label", html);
            Assert.DoesNotContain("p-notification--negative", html);
            Assert.DoesNotContain("Build matrix", html);
            Assert.DoesNotContain("Outcome per run", html);
            Assert.DoesNotContain("duration-chart", html);
            Assert.DoesNotContain("l-aside", html);
            Assert.DoesNotContain("Pass rate", html);
        }
    }

    [Fact]
    public async Task Overview_card_for_stageless_pipeline_has_no_matrix_wording()
    {
        var html = await factory.CreateClient().GetStringAsync("/");
        var card = html[html.IndexOf("<h3 class=\"p-card__title\">Release file generator</h3>")..];
        card = card[..card.IndexOf("</div>")];

        Assert.Contains("Run #42", card);
        Assert.Contains("href=\"pipelines/release-file-generator\">Latest run</a>", card);
        Assert.Contains("href=\"pipelines/release-file-generator/history\">History</a>", card);
        Assert.DoesNotContain("Matrix", card);
        Assert.DoesNotContain("passed", card);
        Assert.Contains("href=\"pipelines/packages\">Matrix</a>", html);
        Assert.Contains("passed /", html);
    }

    [Theory]
    [InlineData("/pipelines/nope")]
    [InlineData("/pipelines/nope/history")]
    [InlineData("/snaps/nope")]
    public async Task Unknown_names_are_404(string url)
    {
        var r = await factory.CreateClient().GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }

    [Fact]
    public async Task Old_routes_redirect_permanently()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var r = await client.GetAsync("/vmr-daily");
        Assert.Equal(HttpStatusCode.MovedPermanently, r.StatusCode);
        Assert.Equal("/pipelines/vmr", r.Headers.Location!.OriginalString);
    }
}

public class FailureTests
{
    [Fact]
    public async Task Rate_limit_renders_a_notice_not_a_crash()
    {
        using var factory = new DashboardFactory { Respond = _ =>
        {
            var r = FakeHandler.Json("""{"message":"API rate limit exceeded"}""", HttpStatusCode.Forbidden);
            r.Headers.Add("x-ratelimit-remaining", "0");
            r.Headers.Add("x-ratelimit-reset", "1796572800");
            return r;
        } };
        var client = factory.CreateClient();

        foreach (var url in new[] { "/", "/pipelines/packages", "/pipelines/vmr/history", "/pipelines/release-file-generator", "/snaps/netcoredbg", "/snaps", "/snaps/content" })
        {
            var r = await client.GetAsync(url);
            var html = await r.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Contains("p-notification--negative", html);
        }
        Assert.Contains("rate limited until", await client.GetStringAsync("/pipelines/packages"));
    }

    [Fact]
    public async Task Semver_edge_snap_page_does_not_need_upstream_commits()
    {
        using var factory = new DashboardFactory { Respond = r => r.RequestUri!.AbsolutePath.EndsWith("/commits")
            ? FakeHandler.Json("""{"message":"boom"}""", HttpStatusCode.InternalServerError)
            : DashboardFactory.FromFixtures(r) };

        var html = await factory.CreateClient().GetStringAsync("/snaps/powershell");

        Assert.Contains("Release streams", html);
        Assert.DoesNotContain("p-notification--negative", html);
    }

    [Fact]
    public void Broken_job_regex_fails_fast_at_startup()
    {
        using var factory = new DashboardFactory { Settings = new()
        {
            ["Dashboard:Pipelines:0:Stages:1:JobPattern"] = "^Build (unclosed",
        } };

        var e = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains("Pipeline 'packages' stage 'Build': invalid JobPattern regex", e.Message);
    }

    [Fact]
    public void Snap_named_content_is_rejected_and_no_upstream_is_accepted()
    {
        var o = MatrixBuilderTests.Options;
        var v = new Models.DashboardOptionsValidator();

        Assert.True(v.Validate(null, o).Succeeded, v.Validate(null, o).FailureMessage); // the shipped appsettings.json
        Assert.True(v.Validate(null, o with { Snaps = [new() { Name = "dotnet", Repository = "canonical/dotnet-snap" }] }).Succeeded);
        var bad = v.Validate(null, o with { Snaps = [new() { Name = "content", Repository = "r" }] });
        Assert.True(bad.Failed);
        Assert.Contains("'content' is reserved", bad.FailureMessage);
        Assert.True(v.Validate(null, o with { Snaps = [new() { Name = "x", Repository = "r", UpstreamBranch = "main" }] }).Failed);
        Assert.True(v.Validate(null, o with { Snaps = [new() { Name = "x", Repository = "r", Streams = [new() { Snap = "x", Workflow = "w.yaml", BuildInfo = "http://insecure" }] }] }).Failed);
        Assert.True(v.Validate(null, o with { ContentSnaps = o.ContentSnaps! with { Kinds = [] } }).Failed);
    }

    [Fact]
    public void Regex_without_named_groups_is_rejected()
    {
        var o = MatrixBuilderTests.Options with { };
        var bad = o.Pipelines[0] with { Stages = [new() { Name = "X", JobPattern = "^build (.+)$" }] };

        var result = new Models.DashboardOptionsValidator().Validate(null, o with { Pipelines = [bad] });

        Assert.True(result.Failed);
        Assert.Contains("named groups 'version' and 'release'", result.FailureMessage);
    }
}
