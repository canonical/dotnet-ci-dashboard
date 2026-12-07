using Canonical.DotNet.Ci.Dashboard.Models;
using Canonical.DotNet.Ci.Dashboard.Services;

namespace Canonical.DotNet.Ci.Dashboard.Tests;

public class SnapHealthTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
    static readonly SnapOptions PowerShell = new() { Name = "powershell", Repository = "canonical/powershell-snaps", Upstream = "PowerShell/PowerShell", Workflows = ["powershell-stable.yaml"] };

    static SnapChannel Ch(string risk, string version, int daysAgo, string track = "latest") =>
        new(track, risk, version, 1, Now.AddDays(-daysAgo), ["amd64"]);

    static SnapStoreView Store(params SnapChannel[] ch) => new(null, null, null, ch,
        new(ch.Where(c => c.Track == "latest" && c.Risk == "stable").Select(c => new SnapRevision(c.Version, c.Revision, c.CreatedAt, "amd64")).FirstOrDefault(),
            ch.Where(c => c.Track == "latest" && c.Risk == "edge").Select(c => new SnapRevision(c.Version, c.Revision, c.CreatedAt, "amd64")).FirstOrDefault()));

    static WorkflowRun Run(string file, string status = "completed", string? conclusion = "success") =>
        new(1, 1, 1, status, conclusion, "push", "sha", "main", "u", $".github/workflows/{file}", Now, Now, Now);

    static Release Rel(string tag, bool pre = false) => new(tag, tag, "u", Now, pre);

    static SnapSignal Get(IReadOnlyList<SnapSignal> s, string name) => s.Single(x => x.Name == name);

    static IReadOnlyList<SnapSignal> Eval(SnapOptions? s = null, SnapStoreView? store = null, WorkflowRun[]? runs = null, Release[]? releases = null) =>
        SnapHealth.Evaluate(s ?? PowerShell, store ?? Store(Ch("stable", "7.7.0", 5), Ch("edge", "7.7.0", 5)),
            runs ?? [Run("powershell-stable.yaml")], releases ?? [Rel("v7.7.0")], Now);

    [Fact]
    public void Failed_latest_build_is_fail_and_untracked_workflows_are_ignored()
    {
        Assert.Equal(Signal.Fail, Get(Eval(runs: [Run("powershell-stable.yaml", conclusion: "failure")]), "Build").Level);
        Assert.Equal(Signal.Ok, Get(Eval(runs: [Run("powershell-stable.yaml"), Run("powershell-preview.yaml", conclusion: "failure")]), "Build").Level);
        Assert.Equal(Signal.Info, Get(Eval(runs: [Run("powershell-stable.yaml", "in_progress", null)]), "Build").Level);
    }

    [Fact]
    public void Cancelled_latest_build_is_warn()
    {
        var s = Get(Eval(runs: [Run("powershell-stable.yaml", conclusion: "cancelled")]), "Build");
        Assert.Equal((Signal.Warn, "Cancelled: powershell-stable.yaml"), (s.Level, s.Detail));
    }

    [Fact]
    public void Stable_behind_upstream_release_is_warn()
    {
        var s = Eval(store: Store(Ch("stable", "7.4.22", 5)), releases: [Rel("v7.4.23"), Rel("v7.7.0")]);
        Assert.Equal(Signal.Warn, Get(s, "Upstream").Level);
        Assert.Contains("v7.7.0", Get(s, "Upstream").Detail); // highest version, not first listed
    }

    [Fact]
    public void Prerelease_upstream_is_ignored_unless_tracked()
    {
        Release[] releases = [Rel("v7.8.0-preview.1", pre: true), Rel("v7.7.0")];
        Assert.Equal(Signal.Ok, Get(Eval(releases: releases), "Upstream").Level);
        Assert.Equal(Signal.Warn, Get(Eval(s: PowerShell with { TrackPrereleases = true }, releases: releases), "Upstream").Level);
    }

    [Fact]
    public void Edge_30_days_newer_than_stable_is_promotion_warn()
    {
        var lagging = Store(Ch("stable", "7.6.0", 40), Ch("edge", "7.7.0", 10));
        Assert.Equal(Signal.Warn, Get(Eval(store: lagging), "Promotion").Level);
        var otherTrack = Store(Ch("stable", "7.7.0", 5), Ch("edge", "7.7.0", 5), Ch("stable", "7.4.22", 40, "lts"), Ch("edge", "7.6.10", 10, "lts"));
        Assert.Contains("lts:", Get(Eval(store: otherTrack), "Promotion").Detail);
        Assert.Equal(Signal.Ok, Get(Eval(), "Promotion").Level);
    }

    [Fact]
    public void No_stable_channel_is_promotion_warn() =>
        Assert.Equal(Signal.Warn, Get(Eval(store: Store(Ch("edge", "abc1234", 1))), "Promotion").Level);

    [Theory]
    [InlineData(90, Signal.Ok)]
    [InlineData(120, Signal.Warn)]
    [InlineData(200, Signal.Fail)]
    public void Freshness_follows_last_publish(int daysAgo, Signal expected) =>
        Assert.Equal(expected, Get(Eval(store: Store(Ch("stable", "7.7.0", daysAgo))), "Freshness").Level);

    [Fact]
    public void No_upstream_gives_no_upstream_signal() =>
        Assert.DoesNotContain(Eval(s: new SnapOptions { Name = "dotnet", Repository = "canonical/dotnet-snap" }), x => x.Name == "Upstream");

    [Fact]
    public void Streams_compare_each_edge_with_its_own_buildinfo()
    {
        SnapStream St(string title, string snap, string track, string wf) => new() { Title = title, Snap = snap, Track = track, Workflow = wf, BuildInfo = "https://aka.ms/x" };
        var s = new SnapOptions { Name = "powershell", Repository = "canonical/powershell-snaps", Upstream = "PowerShell/PowerShell",
            Streams = [St("Stable", "powershell", "latest", "powershell-stable.yaml"), St("LTS", "powershell", "lts", "powershell-lts.yaml"), St("Preview", "powershell-preview", "latest", "powershell-preview.yaml")] };
        StreamView V(int i, string stable, string edge, string tag, int stableDays = 5, int edgeDays = 5) =>
            new(s.Streams[i], Ch("stable", stable, stableDays), Ch("edge", edge, edgeDays), new(tag, Now), null, null);
        IReadOnlyList<SnapSignal> E(params StreamView[] v) =>
            SnapHealth.Evaluate(s, Store(), [Run("powershell-preview.yaml", conclusion: "failure")], null, Now, v);

        // Preview on the newest rc is up to date even though a newer stable release exists upstream.
        var ok = E(V(0, "7.7.0", "7.7.0", "v7.7.0"), V(2, "7.7.0-rc.1", "7.7.0-rc.1", "v7.7.0-rc.1"));
        Assert.Equal(Signal.Ok, Get(ok, "Upstream").Level);
        Assert.Equal(Signal.Fail, Get(ok, "Build").Level); // stream workflows are tracked without listing Workflows

        var behind = E(V(1, "7.4.22", "7.6.9", "v7.6.10", stableDays: 40, edgeDays: 10));
        Assert.Equal((Signal.Warn, "LTS: edge 7.6.9 behind v7.6.10"), (Get(behind, "Upstream").Level, Get(behind, "Upstream").Detail));
        Assert.Contains("LTS: edge 7.6.9 vs stable 7.4.22", Get(behind, "Promotion").Detail);
        var pending = Get(E(V(1, "7.4.22", "7.6.10", "v7.6.10", stableDays: 6, edgeDays: 0)), "Promotion");
        Assert.Equal((Signal.Info, "Awaiting promotion (LTS: edge 7.6.10 vs stable 7.4.22)"), (pending.Level, pending.Detail));
        Assert.Equal(Signal.Ok, Get(ok, "Promotion").Level);

        var unavailable = E(new StreamView(s.Streams[0], null, null, null, "boom", null));
        Assert.Equal("Stable: upstream unavailable", Get(unavailable, "Upstream").Detail);
    }

    [Fact]
    public void Overall_is_the_worst_signal()
    {
        var view = new SnapHealthView(PowerShell, Store(), [new("A", Signal.Ok, ""), new("B", Signal.Fail, ""), new("C", Signal.Warn, "")], null);
        Assert.Equal(Signal.Fail, view.Overall);
    }

    [Fact]
    public void Content_group_uses_supported_workflows_and_stalest_snap()
    {
        var c = new ContentSnapsOptions
        {
            Repository = "canonical/dotnet-content-snaps",
            Kinds = [new() { Prefix = "dotnet-sdk" }],
        };
        ContentVersion[] versions = [new("8.0", true, "active", null, "dotnet-80.yaml"), new("6.0", false, "eol", "2024-11-12", "dotnet-60.yaml")];
        var store = new Dictionary<string, SnapStoreView?> { ["dotnet-sdk-80"] = Store(Ch("stable", "8.0.1", 120)), ["dotnet-sdk-60"] = null };
        var runs = new Dictionary<string, WorkflowRun> { [".github/workflows/dotnet-60.yaml"] = Run("dotnet-60.yaml", conclusion: "failure"), [".github/workflows/dotnet-80.yaml"] = Run("dotnet-80.yaml") };

        var s = SnapHealth.EvaluateContent(c, versions, store, runs, Now);

        Assert.Equal(Signal.Ok, Get(s, "Build").Level);
        Assert.Equal(Signal.Warn, Get(s, "Freshness").Level);
        Assert.StartsWith("dotnet-sdk-80:", Get(s, "Freshness").Detail);
    }
}
