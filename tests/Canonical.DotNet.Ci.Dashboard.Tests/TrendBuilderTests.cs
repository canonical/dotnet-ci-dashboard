using Canonical.DotNet.Ci.Dashboard.Services;

namespace Canonical.DotNet.Ci.Dashboard.Tests;

public class TrendBuilderTests
{
    static readonly DateTimeOffset Day1 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    static readonly DateOnly D1 = new(2026, 12, 1), D2 = new(2026, 12, 2);

    static Snapshot S(DateTimeOffset at, PipelinePoint[]? p = null, SnapPoint[]? s = null, ArchivePoint[]? a = null) =>
        new(Snapshot.CurrentSchema, at, ".NET", p ?? [], s ?? [], a ?? []);

    static PipelinePoint Run(long id, string? conclusion, double? seconds, string slug = "vmr") => new(slug, id, conclusion, seconds);

    // Day 1: run 1 seen in progress then passed (three snapshots), run 2 failed, run 3 in another pipeline. Day 2: run 2 seen again, run 4 passed.
    internal static readonly Snapshot[] Fixture =
    [
        S(Day1.AddHours(1), [Run(1, null, null), Run(3, "failure", 999, "packages")],
            [new("dotnet", "latest/edge", "1.0", 1, Day1.AddHours(-24)), new("dotnet", "latest/stable", "0.9", 0, Day1.AddDays(-30))],
            [new("dotnet10", "noble", "10.0.1", "10.0.2", 3, 2)]),
        S(Day1.AddHours(2), [Run(1, "success", 600)], a: [new("dotnet10", "noble", "10.0.1", "10.0.2", 4, 2)]),
        S(Day1.AddHours(3), [Run(1, "success", 600), Run(2, "failure", 300)]),
        S(Day1.AddHours(26), [Run(2, "failure", 300), Run(4, "success", 120)],
            [new("dotnet", "latest/edge", "1.1", 2, Day1.AddHours(20)), new("dotnet", "latest/stable", "1.0", 1, Day1.AddHours(24)), new("dotnet", "latest/stable/hotfix", "1.0", 1, Day1)],
            [new("dotnet10", "noble", "10.0.2", null, 0, 3), new("dotnet10", "jammy", "10.0.2", null, 0, 3)]),
    ];

    [Fact]
    public void Pass_rate_counts_each_finished_run_once_on_the_day_it_was_first_seen()
    {
        Assert.Equal([(D1, 50.0), (D2, 100.0)], TrendBuilder.PassRate(Fixture, "vmr"));
        Assert.Equal([(D1, 0.0)], TrendBuilder.PassRate(Fixture, "packages"));
    }

    [Fact]
    public void Median_duration_uses_each_run_once()
    {
        Assert.Equal([(D1, 450.0), (D2, 120.0)], TrendBuilder.MedianDuration(Fixture, "vmr")); // (600 + 300) / 2, run 2 not again on day 2
        Assert.Equal([(D1, 2.0)], TrendBuilder.MedianDuration([S(Day1, [Run(1, "success", 1), Run(2, "success", 2), Run(3, "success", 9)])], "vmr"));
    }

    [Fact]
    public void Archive_lag_keeps_the_days_last_value_and_proposed_age()
    {
        Assert.Equal([(D1, (int?)4, (double?)(1 / 24.0)), (D2, 0, null)], TrendBuilder.ArchiveLag(Fixture, "dotnet10", "noble"));
        Assert.Equal([(D2, (int?)0, (double?)null)], TrendBuilder.ArchiveLag(Fixture, "dotnet10", "jammy"));
    }

    [Fact]
    public void Promotion_lag_is_edge_first_seen_to_stable_first_seen_for_the_same_version()
    {
        // 1.0: on edge in the +1h snapshot, on stable in the +26h one. 0.9 was never seen on edge; the hotfix branch is ignored.
        Assert.Equal([(D2, "latest", 25 / 24.0)], TrendBuilder.PromotionLag(Fixture, "dotnet"));

        // One revision keeps its created-at (ReleasedAt) on every channel: the lag comes from the snapshot times.
        var created = Day1.AddDays(-10);
        SnapPoint On(string risk) => new("x", $"latest/{risk}", "1.0", 1, created);
        var promoted = new[] { S(Day1, s: [On("edge")]), S(Day1.AddDays(1), s: [On("edge")]), S(Day1.AddDays(2), s: [On("edge"), On("stable")]), S(Day1.AddDays(3), s: [On("stable")]) };
        Assert.Equal([(new DateOnly(2026, 12, 3), "latest", 2.0)], TrendBuilder.PromotionLag(promoted, "x"));

        // Already on stable when the range starts, or a later edge rebuild of the stable version: not a promotion.
        Assert.Empty(TrendBuilder.PromotionLag([S(Day1, s: [On("edge"), On("stable")])], "x"));
        Assert.Empty(TrendBuilder.PromotionLag([S(Day1, s: [On("stable")]), S(Day1.AddDays(1), s: [On("edge"), On("stable")])], "x"));

        // Two versions reach stable on Dec 3 (after 2 days and 1 day on edge): one point, the longest lag.
        SnapPoint V(string risk, string version) => new("x", $"latest/{risk}", version, 1, created);
        var sameDay = new[] { S(Day1, s: [V("edge", "1.0")]), S(Day1.AddDays(1), s: [V("edge", "1.1")]), S(Day1.AddDays(2), s: [V("stable", "1.0")]), S(Day1.AddDays(2).AddHours(1), s: [V("stable", "1.1")]) };
        Assert.Equal([(new DateOnly(2026, 12, 3), "latest", 2.0)], TrendBuilder.PromotionLag(sameDay, "x"));
    }

    [Fact]
    public void Open_bugs_per_day()
    {
        Assert.Equal([(D1, 2), (D2, 3)], TrendBuilder.OpenBugs(Fixture, "dotnet10"));
    }

    [Fact]
    public void Empty_input_gives_empty_series()
    {
        Assert.Empty(TrendBuilder.PassRate([], "vmr"));
        Assert.Empty(TrendBuilder.MedianDuration([], "vmr"));
        Assert.Empty(TrendBuilder.ArchiveLag([], "dotnet10", "noble"));
        Assert.Empty(TrendBuilder.PromotionLag([], "dotnet"));
        Assert.Empty(TrendBuilder.OpenBugs([], "dotnet10"));
        Assert.Empty(TrendBuilder.PassRate(Fixture, "nope"));
    }
}
