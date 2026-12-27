using System.Net;
using Canonical.DotNet.Ci.Dashboard.Models;
using Canonical.DotNet.Ci.Dashboard.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Tests;

public sealed class SnapshotTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("snapshots-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    readonly ListLogger log = new();

    SnapshotStore Store() => new(Options.Create(new DashboardOptions { Snapshots = new() { Path = dir } }), log);

    static Snapshot At(DateTimeOffset at, string slug = "vmr") =>
        new(Snapshot.CurrentSchema, at, ".NET", [new(slug, 1, "success", 60)], [new("dotnet", "latest/stable", "1.0", 3, at)], [new("dotnet10", "noble", "10.0.1", null, 2, 1)]);

    static readonly DateTimeOffset Dec = new(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Snapshot_interval_under_5_minutes_fails_fast_at_startup()
    {
        using var factory = new DashboardFactory { Settings = new() { ["Dashboard:Snapshots:IntervalMinutes"] = "1" } };

        var e = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains("Dashboard:Snapshots:IntervalMinutes must be at least 5", e.Message);
    }

    [Fact]
    public async Task Appends_read_back_in_order()
    {
        var store = Store();
        foreach (var i in Enumerable.Range(0, 3)) await store.AppendAsync(At(Dec.AddHours(i), $"p{i}"));

        var read = await store.ReadAsync(Dec);

        Assert.Equal(["p0", "p1", "p2"], read.Select(s => s.Pipelines[0].Slug));
        Assert.Equal(At(Dec).Archive, read[0].Archive);
        Assert.Equal(2, (await store.ReadAsync(Dec.AddHours(1))).Count);
    }

    [Fact]
    public async Task Corrupted_lines_and_unknown_schema_are_skipped()
    {
        var store = Store();
        await store.AppendAsync(At(Dec));
        await File.AppendAllTextAsync(Path.Combine(dir, "2026-12.jsonl"), "{\"schemaVersion\":1,\"at\":\"2026-12-1\n\n{\"schemaVersion\":99,\"at\":\"2026-12-11T01:00:00Z\"}\n"
            + "{\"schemaVersion\":1,\"at\":\"2026-12-11T01:00:00Z\"}\n" // current schema, fields missing
            + "{\"schemaVersion\":1,\"at\":\"2026-12-11T01:00:00Z\",\"toolchain\":\".NET\",\"pipelines\":null,\"snaps\":[],\"archive\":[]}\n");
        await store.AppendAsync(At(Dec.AddHours(2))); // ends the file with a newline, which is not a line

        Assert.Equal([Dec, Dec.AddHours(2)], (await store.ReadAsync(Dec)).Select(s => s.At));
        var file = Path.Combine(dir, "2026-12.jsonl");
        Assert.Equal([$"Skipping unreadable snapshot at {file}:2", $"Skipping unreadable snapshot at {file}:3", $"Skipping unreadable snapshot at {file}:4",
            $"Skipping unreadable snapshot at {file}:5", $"Skipping unreadable snapshot at {file}:6"], log.Messages);
    }

    [Fact]
    public async Task Month_boundary_writes_two_files()
    {
        var store = Store();
        var newYear = new DateTimeOffset(2027, 1, 1, 0, 30, 0, TimeSpan.Zero);
        await store.AppendAsync(At(newYear.AddHours(-1)));
        await store.AppendAsync(At(newYear.ToOffset(TimeSpan.FromHours(-5)))); // still January in UTC

        Assert.Equal(["2026-12.jsonl", "2027-01.jsonl"], Directory.GetFiles(dir).Select(Path.GetFileName).Order());
        Assert.Equal(2, (await store.ReadAsync(Dec)).Count);
        Assert.Single(await store.ReadAsync(newYear));
    }

    [Fact]
    public async Task Concurrent_appends_do_not_interleave()
    {
        var store = Store();
        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => Task.Run(() => store.AppendAsync(At(Dec.AddMinutes(i), new string('x', 5000) + i)))));

        Assert.Equal(50, File.ReadAllLines(Path.Combine(dir, "2026-12.jsonl")).Length);
        Assert.Equal(Enumerable.Range(0, 50).Select(i => new string('x', 5000) + i).Order(), (await store.ReadAsync(Dec)).Select(s => s.Pipelines[0].Slug).Order());
    }

    static async Task<Snapshot> Collect(DashboardFactory factory)
    {
        factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        return await SnapshotCollector.CollectAsync(scope.ServiceProvider, NullLogger.Instance);
    }

    [Fact]
    public async Task Collector_fills_every_section_from_fixtures()
    {
        using var factory = new DashboardFactory();

        var s = await Collect(factory);

        Assert.Equal((Snapshot.CurrentSchema, ".NET"), (s.SchemaVersion, s.Toolchain));
        Assert.Equal(["packages", "vmr", "release-file-generator"], s.Pipelines.Select(p => p.Slug));
        Assert.Contains(s.Pipelines, p => p is { Slug: "release-file-generator", RunId: 26100000002, DurationSeconds: 385 }); // run-only: run timestamps
        // vmr-runs.json was updated_at seven months after it ran: the duration comes from its jobs (03:05:55 to 09:35:14), not updated_at.
        Assert.Equal(6 * 3600 + 29 * 60 + 19, s.Pipelines.Single(p => p.Slug == "vmr").DurationSeconds);
        Assert.Contains(s.Snaps, p => p is { Snap: "powershell", Channel: "lts/stable", Version: "7.4.22" });
        Assert.Contains(s.Snaps, p => p.Snap == "powershell-preview");
        Assert.Contains(s.Archive, p => p is { Source: "dotnet10", Series: "noble", Current: "10.0.116-10.0.16-0ubuntu1~24.04.1", OpenBugs: 2 });
    }

    [Fact]
    public async Task Staged_pipeline_without_matching_jobs_has_no_duration()
    {
        const string none = "^nomatch \\((?<release>x), (?<version>y)\\)$";
        using var factory = new DashboardFactory { Settings = new() { ["Dashboard:Pipelines:1:Stages:0:JobPattern"] = none, ["Dashboard:Pipelines:1:Stages:1:JobPattern"] = none } };

        var vmr = (await Collect(factory)).Pipelines.Single(p => p.Slug == "vmr");

        Assert.Null(vmr.DurationSeconds); // not updated_at - run_started_at (~18.2M s in this fixture)
    }

    [Fact]
    public async Task Launchpad_failure_only_empties_the_archive()
    {
        using var factory = new DashboardFactory { Respond = r => r.RequestUri!.Host == "api.launchpad.net"
            ? FakeHandler.Json("""{"message":"boom"}""", HttpStatusCode.InternalServerError)
            : DashboardFactory.FromFixtures(r) };

        var s = await Collect(factory);

        Assert.Empty(s.Archive);
        Assert.Equal(3, s.Pipelines.Length);
        Assert.NotEmpty(s.Snaps);
    }
}

class ListLogger : ILogger<SnapshotStore>
{
    public List<string> Messages { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => true;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? e, Func<TState, Exception?, string> format) => Messages.Add(format(state, e));
}
