using System.Text.RegularExpressions;
using Canonical.DotNet.Ci.Dashboard.Models;

namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>Ubuntu archive vs upstream per series. Pure, so the rules are unit tested with a fixed date.</summary>
public static class ArchiveHealth
{
    public const int LagFailDays = 14;
    public const int ProposedWarnDays = 3;

    static readonly string[] ReleasedPockets = ["Release", "Updates", "Security"];

    /// <param name="series">Columns to evaluate; a series the manifests do not list, or with nothing published in its archive, is skipped (rendered as not shipped).</param>
    public static IReadOnlyList<ArchiveSeriesView> Evaluate(
        UbuntuPackage p, IReadOnlyList<ArchivePublication> pubs, DotNetChannel? upstream, IReadOnlyList<string> series, string versionRegex, DateOnly today)
    {
        var regex = new Regex(versionRegex);
        var latest = Version.TryParse(upstream?.LatestRelease, out var u) ? u : null;
        return [.. series.Where(s => p.ArchiveBySeries.TryGetValue(s, out var a)
            && (!LaunchpadService.ArchivePaths.ContainsKey(a) || pubs.Any(x => x.Archive == a && x.Series == s))).Select(s =>
        {
            var archive = p.ArchiveBySeries[s];
            var v = !LaunchpadService.ArchivePaths.ContainsKey(archive)
                ? new ArchiveSeriesView(s, archive, null, null, null, null, Signal.Info, "Unknown archive", $"Unknown archive '{archive}' in the manifest")
                : Series(s, archive, [.. pubs.Where(x => x.Archive == archive && x.Series == s)], regex, upstream, latest, today);
            // With nothing released the real state (Not released, Unknown archive) is the useful label.
            return p.Eol ? v with { Level = Signal.Info, Label = v.Current is null ? v.Label : "End of life" } : v;
        })];
    }

    static ArchiveSeriesView Series(string series, string archive, List<ArchivePublication> pubs, Regex regex, DotNetChannel? upstream, Version? latest, DateOnly today)
    {
        var released = pubs.Where(x => ReleasedPockets.Contains(x.Pocket))
            .Select(x => (Pub: x, Key: Key(regex, x.Version))).ToList();
        // The newest upload unparsed means its rank is unknown: report it rather than an older parsed one.
        // Only in -proposed: MaxBy on value tuples throws when empty; the default (null Pub) means "Not released".
        var newest = released.DefaultIfEmpty().MaxBy(x => x.Pub?.Published);
        var current = newest.Key is null ? newest
            : released.OrderByDescending(x => x.Key).ThenByDescending(x => x.Pub.Published).First();
        var proposed = pubs.Where(x => x.Pocket == "Proposed").MaxBy(x => x.Published);
        int? proposedDays = proposed is null ? null : today.DayNumber - DateOnly.FromDateTime(proposed.Published.UtcDateTime).DayNumber;

        // A pre-release (10.0.0~rc1) is behind the final release with the same number.
        int? lag = current.Key is { } k && latest is not null && (k.V < latest || k.V == latest && !k.Final)
            ? upstream!.LatestReleaseDate is { } d ? today.DayNumber - d.DayNumber : 0 : null;
        var (level, label, detail) =
            current.Pub is null ? (Signal.Info, "Not released", "Only in -proposed")
            : current.Key is null ? (Signal.Info, "Unparsed", $"{current.Pub.Version} does not match the VersionRegex")
            : latest is null ? (Signal.Info, "No upstream", $"No upstream release for {upstream?.ChannelVersion ?? "this channel"} in Microsoft's index")
            : lag is { } days ? (days > LagFailDays ? Signal.Fail : Signal.Warn, $"Behind {days} days",
                $"{current.Pub.Version} behind upstream {upstream!.LatestRelease}, released {days} days ago")
            : (Signal.Ok, "Up to date", $"At or ahead of upstream {upstream!.LatestRelease}");
        if (proposedDays > ProposedWarnDays)
        {
            level = (Signal)Math.Max((int)level, (int)Signal.Warn);
            detail += $"; {proposed!.Version} in -proposed for {proposedDays} days";
        }
        return new(series, archive, current.Pub, proposed, proposedDays, lag, level, label, detail);
    }

    /// <summary>The <c>v</c> group as a version, Final false when a <c>~</c> pre-release suffix follows it; null when unparsed.</summary>
    static (Version V, bool Final)? Key(Regex regex, string version)
    {
        var m = regex.Match(version);
        var g = m.Groups["v"];
        if (!m.Success || !Version.TryParse(g.Value, out var v)) return null;
        var end = g.Index + g.Length;
        return (v, end >= version.Length || version[end] != '~');
    }
}
