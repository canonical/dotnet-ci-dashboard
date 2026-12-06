using System.Text.Json;
using Canonical.DotNet.Ci.Dashboard.Services;

namespace Canonical.DotNet.Ci.Dashboard.Tests;

public class SnapServiceTests
{
    static readonly JsonSerializerOptions Kebab = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower };

    [Fact]
    public void Picks_amd64_stable_and_edge_from_fixture()
    {
        var info = JsonSerializer.Deserialize<StoreInfo>(Fixture.Text("snap-netcoredbg.json"), Kebab)!;

        var ch = SnapService.PickChannels(info);

        Assert.Equal(("3.2.0-1092", 14, "amd64"), (ch.Stable!.Version, ch.Stable.Revision, ch.Stable.Architecture));
        Assert.Equal(("9744e1f", 16), (ch.Edge!.Version, ch.Edge.Revision));
    }

    [Fact]
    public void Falls_back_to_first_architecture_and_null_when_absent()
    {
        var info = new StoreInfo([new(new StoreChannel("arm64", "stable", "latest"), "1.0", 3, DateTimeOffset.UnixEpoch)]);

        var ch = SnapService.PickChannels(info);

        Assert.Equal("arm64", ch.Stable!.Architecture);
        Assert.Null(ch.Edge);
    }

    [Theory]
    [InlineData("v2.2.1", "2.2.1", true)]
    [InlineData("2.2.1", "v2.2.1", true)]
    [InlineData("3.2.0-1092", "3.2.0-1092", true)]
    [InlineData("v2.2.1", "2.2.10", false)]
    [InlineData("v2.2.1", "", false)]
    [InlineData("v2.2.1", null, false)]
    public void Release_matches_store_version_ignoring_v(string tag, string? version, bool expected) =>
        Assert.Equal(expected, SnapService.IsPublishedRelease(tag, version));

    [Theory]
    [InlineData("9744e1f051866215611b8440c638042aa2aa2f72", "9744e1f", true)]
    [InlineData("0343d25578fea850d893cd9662c4fd58784304a8", "9744e1f", false)]
    [InlineData("9744e1f051866215611b8440c638042aa2aa2f72", "3.2.0-1092", false)]
    [InlineData("9744e1f051866215611b8440c638042aa2aa2f72", "97", false)] // too short to be a sha
    public void Commit_matches_edge_sha_prefix(string sha, string edge, bool expected) =>
        Assert.Equal(expected, SnapService.IsPublishedCommit(sha, edge));
}
