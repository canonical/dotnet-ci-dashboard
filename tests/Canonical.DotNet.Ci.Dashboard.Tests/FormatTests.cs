using Canonical.DotNet.Ci.Dashboard.Models;
using Canonical.DotNet.Ci.Dashboard.Services;

namespace Canonical.DotNet.Ci.Dashboard.Tests;

public class FormatTests
{
    [Fact]
    public void Duration()
    {
        Assert.Equal("0s", Format.Duration(TimeSpan.Zero));
        Assert.Equal("45s", Format.Duration(TimeSpan.FromSeconds(45)));
        Assert.Equal("5m 07s", Format.Duration(TimeSpan.FromSeconds(307)));
        Assert.Equal("1h 02m", Format.Duration(TimeSpan.FromMinutes(62)));
        Assert.Equal("26h 00m", Format.Duration(TimeSpan.FromHours(26)));
        Assert.Equal("—", Format.Duration(null));
    }

    [Fact]
    public void Ago()
    {
        var now = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("3 hours ago", Format.Ago(now.AddHours(-3), now));
        Assert.Equal("1 minute ago", Format.Ago(now.AddSeconds(-90), now));
        Assert.Equal("just now", Format.Ago(now, now));
        Assert.Equal("2 days ago", Format.Ago(now.AddDays(-2.5), now));
        Assert.Equal("—", Format.Ago(null, now));
    }

    [Fact]
    public void Bytes()
    {
        Assert.Equal("1.4 GB", Format.Bytes(1_500_000_000));
        Assert.Equal("222.1 MB", Format.Bytes(232_870_091));
        Assert.Equal("512 B", Format.Bytes(512));
        Assert.Equal("0 B", Format.Bytes(0));
    }

    [Fact]
    public void ShortSha()
    {
        Assert.Equal("9744e1f", Format.ShortSha("9744e1f051866215611b8440c638042aa2aa2f72"));
        Assert.Equal("abcde", Format.ShortSha("abcde"));
        Assert.Equal("", Format.ShortSha(null));
    }

    [Fact]
    public void RunDuration()
    {
        var start = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        var run = new WorkflowRun(1, 1, 1, "completed", "success", "push", "sha", "main", "u", null, start, start, start.AddMinutes(10));
        var now = start.AddHours(1);

        Assert.Equal(TimeSpan.FromMinutes(10), Format.RunDuration(run, now));
        Assert.Equal(TimeSpan.FromHours(1), Format.RunDuration(run with { Status = "in_progress" }, now));
        Assert.Null(Format.RunDuration(run with { RunStartedAt = null }, now));
    }
}
