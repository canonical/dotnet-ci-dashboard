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
}
