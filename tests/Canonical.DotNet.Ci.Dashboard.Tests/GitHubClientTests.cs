using System.Net;
using Canonical.DotNet.Ci.Dashboard.Models;
using Canonical.DotNet.Ci.Dashboard.Services;
using Microsoft.Extensions.Caching.Memory;
using CacheExtensions = Canonical.DotNet.Ci.Dashboard.Services.CacheExtensions;

namespace Canonical.DotNet.Ci.Dashboard.Tests;

public class GitHubClientTests
{
    static (GitHubClient, FakeHandler) Create(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new FakeHandler(respond);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") };
        return (new GitHubClient(http, new MemoryCache(new MemoryCacheOptions())), handler);
    }

    [Fact]
    public async Task Second_call_is_served_from_cache()
    {
        var (gh, handler) = Create(_ => FakeHandler.Json(Fixture.Text("packages-runs.json")));

        var a = await gh.GetAsync<RunList>("repos/o/r/actions/runs", GitHubClient.Short);
        var b = await gh.GetAsync<RunList>("repos/o/r/actions/runs", GitHubClient.Short);

        Assert.Single(handler.Requests);
        Assert.Same(a, b);
        Assert.Equal(47249919690, a.WorkflowRuns[0].Id);
    }

    [Fact]
    public async Task Pages_are_merged_until_total_count()
    {
        var (gh, handler) = Create(r => FakeHandler.Json(r.RequestUri!.Query.Contains("page=1")
            ? """{"total_count":3,"jobs":[{"id":1,"run_attempt":1,"name":"a","status":"completed","html_url":"u"},{"id":2,"run_attempt":1,"name":"b","status":"completed","html_url":"u"}]}"""
            : """{"total_count":3,"jobs":[{"id":3,"run_attempt":1,"name":"c","status":"completed","html_url":"u"}]}"""));

        var jobs = await gh.GetAllPagesAsync<JobList, WorkflowJob>("repos/o/r/actions/runs/1/jobs?per_page=2", GitHubClient.Short);

        Assert.Equal([1L, 2L, 3L], jobs.Select(j => j.Id));
        Assert.Equal(["/repos/o/r/actions/runs/1/jobs?per_page=2&page=1", "/repos/o/r/actions/runs/1/jobs?per_page=2&page=2"], handler.Requests);
    }

    [Fact]
    public async Task Rate_limit_names_reset_time_and_token()
    {
        var reset = new DateTimeOffset(2026, 12, 6, 14, 5, 0, TimeSpan.Zero);
        var (gh, _) = Create(_ =>
        {
            var r = FakeHandler.Json("""{"message":"API rate limit exceeded"}""", HttpStatusCode.Forbidden);
            r.Headers.Add("x-ratelimit-remaining", "0");
            r.Headers.Add("x-ratelimit-reset", reset.ToUnixTimeSeconds().ToString());
            return r;
        });

        var e = await Assert.ThrowsAsync<GitHubException>(() => gh.GetAsync<RunList>("repos/o/r/x", GitHubClient.Short));

        Assert.Contains("rate limited until 14:05 UTC", e.Message);
        Assert.Contains("GitHub__Token", e.Message);
    }

    [Fact]
    public async Task Not_found_names_the_path()
    {
        var (gh, _) = Create(_ => FakeHandler.Json("{}", HttpStatusCode.NotFound));

        var e = await Assert.ThrowsAsync<GitHubException>(() =>
            gh.GetAsync<RunList>("repos/canonical/nope/actions/workflows/x.yml/runs?per_page=10", GitHubClient.Short));

        Assert.Contains("repos/canonical/nope/actions/workflows/x.yml/runs", e.Message);
        Assert.DoesNotContain("per_page", e.Message);
    }

    [Fact]
    public async Task Concurrent_misses_share_one_request()
    {
        using var gate = new ManualResetEventSlim();
        var (gh, handler) = Create(_ => { gate.Wait(); return FakeHandler.Json(Fixture.Text("packages-runs.json")); });

        var a = Task.Run(() => gh.GetAsync<RunList>("repos/o/r/actions/runs", GitHubClient.Short));
        var b = Task.Run(() => gh.GetAsync<RunList>("repos/o/r/actions/runs", GitHubClient.Short));
        SpinWait.SpinUntil(() => handler.Requests.Count > 0, 5000);
        await Task.Delay(100); // give the second caller time to reach the handler if it were going to
        gate.Set();

        Assert.Same(await a, await b);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Failure_is_cached_briefly()
    {
        var (gh, handler) = Create(_ => FakeHandler.Json("""{"message":"boom"}""", HttpStatusCode.InternalServerError));

        await Assert.ThrowsAsync<GitHubException>(() => gh.GetAsync<RunList>("repos/o/r/x", GitHubClient.Short));
        await Assert.ThrowsAsync<GitHubException>(() => gh.GetAsync<RunList>("repos/o/r/x", GitHubClient.Short));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Warmup_refresh_refetches_short_entries_once_and_keeps_long_ones()
    {
        var (gh, handler) = Create(_ => FakeHandler.Json(Fixture.Text("packages-runs.json")));
        await gh.GetAsync<RunList>("short", GitHubClient.Short);
        await gh.GetAsync<RunList>("long", GitHubClient.Long);

        CacheExtensions.RefreshBefore.Value = DateTimeOffset.UtcNow + GitHubClient.Short;
        try
        {
            await gh.GetAsync<RunList>("short", GitHubClient.Short);
            await gh.GetAsync<RunList>("short", GitHubClient.Short); // fetched this cycle: reused
            await gh.GetAsync<RunList>("long", GitHubClient.Long);
        }
        finally { CacheExtensions.RefreshBefore.Value = null; }

        Assert.Equal(["/short", "/long", "/short"], handler.Requests);
    }

    class FakeClock : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }

    [Fact]
    public async Task Retries_do_not_extend_the_failure_ttl()
    {
        var clock = new FakeClock();
        var handler = new FakeHandler(_ => FakeHandler.Json("""{"message":"boom"}""", HttpStatusCode.InternalServerError));
        var gh = new GitHubClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") },
            new MemoryCache(new MemoryCacheOptions { Clock = clock }));
        Task Get() => Assert.ThrowsAsync<GitHubException>(() => gh.GetAsync<RunList>("x", GitHubClient.Short));

        await Get();
        clock.UtcNow += TimeSpan.FromSeconds(40);
        await Get(); // cached failure; must not restart the 60s
        Assert.Single(handler.Requests);
        clock.UtcNow += TimeSpan.FromSeconds(30);
        await Get(); // 70s after the failure: fetched again

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Warmup_refresh_keeps_a_rate_limit_until_reset()
    {
        var (gh, handler) = Create(_ =>
        {
            var r = FakeHandler.Json("""{"message":"API rate limit exceeded"}""", HttpStatusCode.Forbidden);
            r.Headers.Add("x-ratelimit-remaining", "0");
            r.Headers.Add("x-ratelimit-reset", DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds().ToString());
            return r;
        });
        await Assert.ThrowsAsync<GitHubException>(() => gh.GetAsync<RunList>("x", GitHubClient.Short));

        CacheExtensions.RefreshBefore.Value = DateTimeOffset.UtcNow.AddHours(2); // past the reset, so only "faulted" can skip it
        try { await Assert.ThrowsAsync<GitHubException>(() => gh.GetAsync<RunList>("x", GitHubClient.Short)); }
        finally { CacheExtensions.RefreshBefore.Value = null; }

        Assert.Single(handler.Requests);
    }
}
