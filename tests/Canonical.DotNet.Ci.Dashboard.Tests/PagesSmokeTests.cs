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

    static HttpResponseMessage FromFixtures(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        var jobs = Regex.Match(path, @"/actions/runs/(\d+)/jobs$");
        var file =
            path.EndsWith("/workflows/dotnet-packages-daily.yml/runs") ? "packages-runs.json"
            : path.EndsWith("/workflows/dotnet-daily.yml/runs") ? "vmr-runs.json"
            : path.EndsWith("/runs/25355560842/jobs") ? "vmr-jobs.json"
            : jobs.Success ? $"packages-jobs-{jobs.Groups[1].Value}.json"
            : path.EndsWith("/runs/47249919690/artifacts") ? "packages-artifacts.json"
            : path.EndsWith("/artifacts") ? "vmr-artifacts.json"
            : path.StartsWith("/v2/snaps/info/") ? "snap-netcoredbg.json"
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
    [InlineData("/snaps/netcoredbg")]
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

        foreach (var url in new[] { "/", "/pipelines/packages", "/pipelines/vmr/history", "/snaps/netcoredbg" })
        {
            var r = await client.GetAsync(url);
            var html = await r.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Contains("p-notification--negative", html);
        }
        Assert.Contains("rate limited until", await client.GetStringAsync("/pipelines/packages"));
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
    public void Regex_without_named_groups_is_rejected()
    {
        var o = MatrixBuilderTests.Options with { };
        var bad = o.Pipelines[0] with { Stages = [new() { Name = "X", JobPattern = "^build (.+)$" }] };

        var result = new Models.DashboardOptionsValidator().Validate(null, o with { Pipelines = [bad] });

        Assert.True(result.Failed);
        Assert.Contains("named groups 'version' and 'release'", result.FailureMessage);
    }
}
