using System.Text.Json.Nodes;
using Canonical.DotNet.Ci.Dashboard.Models;
using Canonical.DotNet.Ci.Dashboard.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Tests;

public class LaunchpadServiceTests
{
    static LaunchpadService Service(FakeHandler handler)
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        var factory = new FakeHttpFactory(handler);
        var options = Options.Create(MatrixBuilderTests.Options);
        var gh = new GitHubClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") }, cache);
        var snaps = new SnapService(new HttpClient(handler), factory, gh, cache, options);
        return new LaunchpadService(factory, cache, gh, snaps, Fixture.Ubuntu, options, Fixture.Clock);
    }

    [Theory]
    [InlineData("10.0", "10.0.16", "https://github.com/dotnet/core/blob/main/release-notes/10.0/10.0.16/10.0.16.md")]
    [InlineData("12.0", "12.0.0-preview.1", "https://github.com/dotnet/core/tree/main/release-notes/12.0")] // preview paths are irregular
    [InlineData("12.0", null, "https://github.com/dotnet/core/tree/main/release-notes/12.0")]
    public void Release_notes_url_links_ga_notes_else_the_channel_folder(string channel, string? latest, string url) =>
        Assert.Equal(url, new DotNetChannel(channel, "active", null, latest).ReleaseNotesUrl);

    [Fact]
    public async Task Manifests_list_supported_series_newest_first()
    {
        var m = await Service(new FakeHandler(DashboardFactory.FromFixtures)).GetManifestsAsync();

        Assert.Equal(["tenacious", "stonking", "resolute", "noble", "jammy"], m.Series);
    }

    [Fact]
    public async Task Manifests_split_active_and_eol()
    {
        var m = await Service(new FakeHandler(DashboardFactory.FromFixtures)).GetManifestsAsync();

        Assert.Equal(["dotnet11", "dotnet10"], m.Packages.Where(p => !p.Eol).Select(p => p.Source));
        Assert.Equal(["dotnet9", "dotnet8", "dotnet7", "dotnet6"], m.Packages.Where(p => p.Eol).Select(p => p.Source));
        var dotnet10 = m.Packages.Single(p => p.Source == "dotnet10");
        Assert.Equal(("10.0", "backports", "ubuntu"), (dotnet10.Channel, dotnet10.ArchiveBySeries["jammy"], dotnet10.ArchiveBySeries["noble"]));
        Assert.Equal(["jammy", "noble"], m.Packages.Single(p => p.Source == "dotnet6").ArchiveBySeries.Keys.Order());
    }

    [Fact]
    public async Task Manifest_download_outside_raw_github_is_refused()
    {
        var list = JsonNode.Parse(Fixture.Text("gh-manifests-list.json"))!;
        list[0]!["download_url"] = "https://evil.example/jammy.json";
        var handler = new FakeHandler(r => r.RequestUri!.AbsolutePath.EndsWith("/Manifests") ? FakeHandler.Json(list.ToJsonString()) : DashboardFactory.FromFixtures(r));

        var e = await Assert.ThrowsAsync<HttpRequestException>(() => Service(handler).GetManifestsAsync());
        Assert.Contains("jammy.json", e.Message);
        Assert.DoesNotContain(handler.Requests, r => r.Contains("evil"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("""[{"channel-version":"10.0","support-phase":"active","source-package-name":"dotnet10"}]""")] // no archive
    [InlineData("""[{"channel-version":"10.0","support-phase":"active","archive":"ubuntu"}]""")] // no source-package-name
    public async Task Malformed_manifest_is_a_source_error(string json)
    {
        var handler = new FakeHandler(r => r.RequestUri!.AbsolutePath.EndsWith("/jammy.json") ? FakeHandler.Json(json) : DashboardFactory.FromFixtures(r));

        var e = await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => Service(handler).GetManifestsAsync());
        Assert.Contains("jammy.json", e.Message);
        Assert.True(GitHubClient.IsSourceError(e));
    }

    [Fact]
    public async Task Manifest_list_500_throws_source_error()
    {
        var handler = new FakeHandler(_ => FakeHandler.Json("""{"message":"boom"}""", System.Net.HttpStatusCode.InternalServerError));

        var e = await Assert.ThrowsAnyAsync<Exception>(() => Service(handler).GetManifestsAsync());
        Assert.True(GitHubClient.IsSourceError(e));
    }

    [Fact]
    public async Task Publications_follow_next_collection_link()
    {
        const string next = "https://api.launchpad.net/devel/ubuntu/+archive/primary?ws.op=getPublishedSources&memo=75&ws.start=75";
        var first = JsonNode.Parse(Fixture.Text("lp-dotnet10-published.json"))!;
        first["next_collection_link"] = next;
        var handler = new FakeHandler(r => FakeHandler.Json(r.RequestUri!.Query.Contains("ws.start=75") ? Fixture.Text("lp-dotnet10-proposed.json") : first.ToJsonString()));

        var pubs = await Service(handler).GetPublicationsAsync("ubuntu", "dotnet10");

        Assert.Equal(["/devel/ubuntu/+archive/primary?ws.op=getPublishedSources&source_name=dotnet10&exact_match=true&status=Published",
            "/devel/ubuntu/+archive/primary?ws.op=getPublishedSources&memo=75&ws.start=75"], handler.Requests);
        Assert.Equal(14, pubs.Count);
        Assert.Equal(new ArchivePublication("ubuntu", "noble", "Security", "10.0.116-10.0.16-0ubuntu1~24.04.1", DateTimeOffset.Parse("2026-12-10T22:41:51.608632Z")),
            pubs.First(p => p.Series == "noble"));
        Assert.Equal(("noble", "10.0.116-10.0.16-0ubuntu2~24.04.1"), pubs.Where(p => p.Pocket == "Proposed").Select(p => (p.Series, p.Version)).Single());
    }

    [Fact]
    public async Task Next_page_outside_launchpad_is_refused()
    {
        var first = JsonNode.Parse(Fixture.Text("lp-dotnet10-proposed.json"))!;
        first["next_collection_link"] = "https://evil.example/";
        var handler = new FakeHandler(_ => FakeHandler.Json(first.ToJsonString()));

        await Assert.ThrowsAsync<HttpRequestException>(() => Service(handler).GetPublicationsAsync("ubuntu", "dotnet10"));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Backports_publications_use_the_ppa_path()
    {
        var handler = new FakeHandler(DashboardFactory.FromFixtures);

        var pubs = await Service(handler).GetPublicationsAsync("backports", "dotnet11");

        Assert.StartsWith("/devel/~dotnet/+archive/ubuntu/backports?", Assert.Single(handler.Requests));
        Assert.Equal(["jammy", "noble", "resolute"], pubs.Select(p => p.Series).Order());
        Assert.All(pubs, p => Assert.Equal("backports", p.Archive));
    }

    [Fact]
    public async Task Open_bugs_is_the_total_size()
    {
        var handler = new FakeHandler(_ => FakeHandler.Json(Fixture.Text("lp-dotnet10-bugs.json")));

        Assert.Equal(2, await Service(handler).GetOpenBugsAsync("dotnet10"));
        Assert.Equal("/devel/ubuntu/+source/dotnet10?ws.op=searchTasks&ws.show=total_size", Assert.Single(handler.Requests));
    }

    [Fact]
    public async Task View_reads_upstream_latest_from_the_releases_index()
    {
        var handler = new FakeHandler(DashboardFactory.FromFixtures);
        var p = new UbuntuPackage("dotnet10", "10.0", false, null, new Dictionary<string, string> { ["noble"] = "ubuntu", ["jammy"] = "backports" });

        var v = await Service(handler).GetViewAsync(p, ["noble", "jammy"]);

        Assert.Equal(("10.0.15", new DateOnly(2026, 11, 10), 2), (v.Upstream!.LatestRelease, v.Upstream.LatestReleaseDate, v.OpenBugs));
        Assert.Equal([("noble", "10.0.116-10.0.16-0ubuntu1~24.04.1"), ("jammy", "10.0.116-10.0.16-0ubuntu1~22.04.1~ppa1")], v.Series.Select(s => (s.Series, s.Current!.Version)));
        Assert.Equal(Signal.Ok, v.Overall);
    }

    [Fact]
    public async Task Eol_view_skips_bugs()
    {
        var handler = new FakeHandler(DashboardFactory.FromFixtures);

        var v = await Service(handler).GetViewAsync(new("dotnet8", "8.0", true, "2026-11-10", new Dictionary<string, string> { ["jammy"] = "ubuntu" }), ["jammy"]);

        Assert.Null(v.OpenBugs);
        Assert.DoesNotContain(handler.Requests, r => r.Contains("searchTasks"));
        Assert.Equal((Signal.Info, "End of life", "8.0.134-8.0.34-0ubuntu1~22.04.1"), (v.Series[0].Level, v.Series[0].Label, v.Series[0].Current!.Version));
    }
}

public class ArchiveHealthTests
{
    static readonly DateOnly Today = new(2026, 12, 11);
    const string Regex = @"^\d+\.\d+\.\d+-(?<v>\d+\.\d+\.\d+)";
    static readonly UbuntuPackage Dotnet10 = new("dotnet10", "10.0", false, null, new Dictionary<string, string> { ["noble"] = "ubuntu", ["jammy"] = "backports" });

    static DotNetChannel Upstream(string version, int daysAgo) => new("10.0", "active", null, version, Today.AddDays(-daysAgo));

    static ArchivePublication Pub(string version, string pocket = "Updates", string series = "noble", int daysAgo = 1, string archive = "ubuntu") =>
        new(archive, series, pocket, version, new DateTimeOffset(Today.AddDays(-daysAgo), TimeOnly.MinValue, TimeSpan.Zero));

    static ArchiveSeriesView One(DotNetChannel upstream, params ArchivePublication[] pubs) =>
        Assert.Single(ArchiveHealth.Evaluate(Dotnet10, pubs, upstream, ["noble"], Regex, Today));

    [Fact]
    public void Up_to_date_is_ok_and_picks_the_highest_released_version()
    {
        var s = One(Upstream("10.0.16", 3), Pub("10.0.115-10.0.15-0ubuntu1~24.04.1"), Pub("10.0.116-10.0.16-0ubuntu1~24.04.1", "Security"), Pub("10.0.105-10.0.5-0ubuntu1", "Release"));

        Assert.Equal((Signal.Ok, "10.0.116-10.0.16-0ubuntu1~24.04.1", null), (s.Level, s.Current!.Version, s.LagDays));
        Assert.Equal("At or ahead of upstream 10.0.16", s.Detail);
    }

    [Fact]
    public void Ahead_of_upstream_is_ok_and_not_called_a_match()
    {
        var s = One(Upstream("10.0.15", 30), Pub("10.0.116-10.0.16-0ubuntu1~24.04.1", "Security"));

        Assert.Equal((Signal.Ok, "At or ahead of upstream 10.0.15"), (s.Level, s.Detail));
    }

    [Fact]
    public void Newest_unparsed_upload_wins_over_an_older_parsed_one()
    {
        var s = One(Upstream("10.0.16", 1), Pub("1:10.0~weird", "Security", daysAgo: 1), Pub("10.0.105-10.0.5-0ubuntu1", "Release", daysAgo: 200));

        Assert.Equal((Signal.Info, "Unparsed", "1:10.0~weird"), (s.Level, s.Label, s.Current!.Version));
        // An older unparsed upload does not hide a newer parsed one.
        Assert.Equal("10.0.116-10.0.16-0ubuntu1~24.04.1", One(Upstream("10.0.16", 1), Pub("1:10.0~weird", "Release", daysAgo: 200), Pub("10.0.116-10.0.16-0ubuntu1~24.04.1")).Current!.Version);
    }

    [Fact]
    public void Behind_upstream_by_3_days_is_warn()
    {
        var s = One(Upstream("10.0.16", 3), Pub("10.0.115-10.0.15-0ubuntu1~24.04.1"));

        Assert.Equal((Signal.Warn, 3, "Behind 3 days"), (s.Level, s.LagDays, s.Label));
    }

    [Fact]
    public void Behind_upstream_by_20_days_is_fail() =>
        Assert.Equal(Signal.Fail, One(Upstream("10.0.16", 20), Pub("10.0.115-10.0.15-0ubuntu1~24.04.1")).Level);

    [Fact]
    public void In_proposed_for_5_days_is_warn_but_2_days_is_not()
    {
        var up = Upstream("10.0.16", 30);
        var current = Pub("10.0.116-10.0.16-0ubuntu1~24.04.1", "Security");

        var s = One(up, current, Pub("10.0.116-10.0.16-0ubuntu2~24.04.1", "Proposed", daysAgo: 5));
        Assert.Equal((Signal.Warn, 5, "10.0.116-10.0.16-0ubuntu1~24.04.1"), (s.Level, s.ProposedDays, s.Current!.Version));
        Assert.Contains("in -proposed for 5 days", s.Detail);

        Assert.Equal(Signal.Ok, One(up, current, Pub("10.0.116-10.0.16-0ubuntu2~24.04.1", "Proposed", daysAgo: 2)).Level);
    }

    [Fact]
    public void Rc_version_parses_and_is_behind_the_final_release()
    {
        var rc = Pub("10.0.100-10.0.0~rc1-0ubuntu1", "Release", daysAgo: 60);

        var s = One(Upstream("10.0.0", 1), rc);
        Assert.Equal((Signal.Warn, "10.0.100-10.0.0~rc1-0ubuntu1"), (s.Level, s.Current!.Version));
        // The final 10.0.0 outranks its rc even though the rc is equal by number.
        Assert.Equal("10.0.100-10.0.0-0ubuntu1~25.04.1", One(Upstream("10.0.0", 1), rc, Pub("10.0.100-10.0.0-0ubuntu1~25.04.1", daysAgo: 90)).Current!.Version);
    }

    [Fact]
    public void Series_not_in_manifest_is_ignored()
    {
        var pubs = new[] { Pub("10.0.116-10.0.16-0ubuntu1~24.04.1"), Pub("10.0.109-10.0.9-0ubuntu1~25.10.1", series: "questing") };

        Assert.Equal(["noble"], ArchiveHealth.Evaluate(Dotnet10, pubs, Upstream("10.0.16", 1), ["questing", "noble"], Regex, Today).Select(s => s.Series));
        Assert.Equal(["tenacious", "stonking", "resolute", "noble", "jammy"], Fixture.Ubuntu.Supported(Today));
    }

    [Fact]
    public void Only_the_manifest_archive_counts()
    {
        var pubs = new[] { Pub("10.0.116-10.0.16-0ubuntu1~22.04.1", series: "jammy"), Pub("10.0.105-10.0.5-0ubuntu1~22.04.1~ppa1", series: "jammy", archive: "backports") };

        var s = Assert.Single(ArchiveHealth.Evaluate(Dotnet10, pubs, Upstream("10.0.16", 3), ["jammy"], Regex, Today));
        Assert.Equal(("backports", "10.0.105-10.0.5-0ubuntu1~22.04.1~ppa1", Signal.Warn), (s.Archive, s.Current!.Version, s.Level));
    }

    [Fact]
    public void Nothing_in_expected_archive_is_not_shipped() =>
        Assert.Empty(ArchiveHealth.Evaluate(Dotnet10, [Pub("10.0.116-10.0.16-0ubuntu1~22.04.1", series: "jammy")], Upstream("10.0.16", 1), ["jammy"], Regex, Today));

    [Fact]
    public void Unknown_archive_is_info()
    {
        var p = Dotnet10 with { ArchiveBySeries = new Dictionary<string, string> { ["noble"] = "nightly" } };

        var s = Assert.Single(ArchiveHealth.Evaluate(p, [Pub("10.0.116-10.0.16-0ubuntu1~24.04.1")], Upstream("10.0.16", 1), ["noble"], Regex, Today));
        Assert.Equal((Signal.Info, "Unknown archive", "nightly"), (s.Level, s.Label, s.Archive));
    }

    [Fact]
    public void Eol_package_is_info_with_newest_raw_version()
    {
        var p = new UbuntuPackage("dotnet6", "6.0", true, "2024-11-12", new Dictionary<string, string> { ["noble"] = "backports" });
        var pubs = new[]
        {
            Pub("6.0.136-0ubuntu1~24.04.1~ppa1", "Release", archive: "backports", daysAgo: 1),
            Pub("6.0.135-0ubuntu1~24.04.1~ppa1", "Release", archive: "backports", daysAgo: 60),
        };

        var s = Assert.Single(ArchiveHealth.Evaluate(p, pubs, new("6.0", "eol", "2024-11-12", "6.0.36", new(2024, 11, 12)), ["noble"], Regex, Today));
        Assert.Equal((Signal.Info, "End of life", "6.0.136-0ubuntu1~24.04.1~ppa1"), (s.Level, s.Label, s.Current!.Version));
    }

    [Fact]
    public void Eol_package_without_release_keeps_its_real_state()
    {
        var p = new UbuntuPackage("dotnet6", "6.0", true, "2024-11-12", new Dictionary<string, string> { ["noble"] = "backports", ["jammy"] = "nightly", ["resolute"] = "backports" });
        var pubs = new[] { Pub("6.0.136-0ubuntu1~24.04.1~ppa1", "Proposed", archive: "backports") };

        var s = ArchiveHealth.Evaluate(p, pubs, null, ["resolute", "noble", "jammy"], Regex, Today);
        Assert.Equal([("noble", "Not released", Signal.Info), ("jammy", "Unknown archive", Signal.Info)], s.Select(x => (x.Series, x.Label, x.Level))); // resolute: nothing published
    }

    [Fact]
    public void Unmatched_version_is_unparsed_info() =>
        Assert.Equal((Signal.Info, "Unparsed"), One(Upstream("10.0.16", 1), Pub("1:10.0~weird")) is var s ? (s.Level, s.Label) : default);
}
