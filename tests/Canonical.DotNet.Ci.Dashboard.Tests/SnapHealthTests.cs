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
            Versions = [new() { Version = "8.0", Supported = true, Workflow = "dotnet-80.yaml" }, new() { Version = "6.0", Workflow = "dotnet-60.yaml" }],
        };
        var store = new Dictionary<string, SnapStoreView?> { ["dotnet-sdk-80"] = Store(Ch("stable", "8.0.1", 120)), ["dotnet-sdk-60"] = null };
        var runs = new Dictionary<string, WorkflowRun> { [".github/workflows/dotnet-60.yaml"] = Run("dotnet-60.yaml", conclusion: "failure"), [".github/workflows/dotnet-80.yaml"] = Run("dotnet-80.yaml") };

        var s = SnapHealth.EvaluateContent(c, store, runs, Now);

        Assert.Equal(Signal.Ok, Get(s, "Build").Level);
        Assert.Equal(Signal.Warn, Get(s, "Freshness").Level);
        Assert.StartsWith("dotnet-sdk-80:", Get(s, "Freshness").Detail);
    }
}
