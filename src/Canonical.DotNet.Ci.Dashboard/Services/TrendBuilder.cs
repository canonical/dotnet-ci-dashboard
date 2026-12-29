namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>Daily (UTC) series for the trends page; days without data are left out.</summary>
public static class TrendBuilder
{
    static DateOnly Day(DateTimeOffset t) => DateOnly.FromDateTime(t.UtcDateTime);

    /// <summary>Each run once (many snapshots see it): on the day it was first seen, as it was last seen (a run first seen in progress finishes later).</summary>
    static IEnumerable<(DateOnly Day, PipelinePoint Run)> Runs(IEnumerable<Snapshot> snapshots, string slug) =>
        snapshots.OrderBy(s => s.At)
            .SelectMany(s => s.Pipelines.Where(p => p.Slug == slug).Select(p => (s.At, Point: p)))
            .GroupBy(x => x.Point.RunId)
            .Select(g => (Day(g.First().At), g.Last().Point));

    /// <summary>Percent of the day's finished runs that succeeded.</summary>
    public static (DateOnly Day, double Rate)[] PassRate(IEnumerable<Snapshot> snapshots, string slug) =>
        [.. Runs(snapshots, slug).Where(r => r.Run.Conclusion is not null).GroupBy(r => r.Day, r => r.Run)
            .Select(g => (g.Key, 100.0 * g.Count(r => r.Conclusion == "success") / g.Count())).OrderBy(x => x.Item1)];

    public static (DateOnly Day, double Seconds)[] MedianDuration(IEnumerable<Snapshot> snapshots, string slug) =>
        [.. Runs(snapshots, slug).Where(r => r.Run.DurationSeconds is not null).GroupBy(r => r.Day, r => r.Run.DurationSeconds!.Value)
            .Select(g => (g.Key, Median([.. g.Order()]))).OrderBy(x => x.Item1)];

    static double Median(double[] v) => v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) / 2;

    /// <summary>The day's last lag behind upstream, and how long the current -proposed version has been there.</summary>
    // shortcut: -proposed age counts from the first snapshot read, so a version already there before the range start is undercounted; read further back if that matters.
    public static (DateOnly Day, int? LagDays, double? ProposedDays)[] ArchiveLag(IEnumerable<Snapshot> snapshots, string source, string series)
    {
        var points = new List<(DateOnly Day, int? LagDays, double? ProposedDays)>();
        (string Version, DateTimeOffset Since)? proposed = null;
        foreach (var (at, a) in snapshots.OrderBy(s => s.At).SelectMany(s => s.Archive.Where(a => a.Source == source && a.Series == series).Select(a => (s.At, a))))
        {
            if (a.Proposed != proposed?.Version) proposed = a.Proposed is null ? null : (a.Proposed, at);
            var p = (Day(at), a.LagDays, proposed is { } x ? (at - x.Since).TotalDays : (double?)null);
            if (points.Count > 0 && points[^1].Day == p.Item1) points[^1] = p;
            else points.Add(p);
        }
        return [.. points];
    }

    /// <summary>
    /// Per promotion (on the day stable was first seen with it): days from the snapshot that first saw a version on edge to the one
    /// that first saw it on stable, within one track. Snapshot times, not ReleasedAt: a revision keeps its created-at on every channel.
    /// Edge must be seen strictly first, so versions already on stable when the range starts (and edge rebuilds) are left out.
    /// One point per day and track: the longest lag when several versions reached stable that day.
    /// </summary>
    public static (DateOnly Day, string Track, double Days)[] PromotionLag(IEnumerable<Snapshot> snapshots, string snap)
    {
        var points = snapshots.SelectMany(s => s.Snaps.Select(p => (s.At, p)))
            .Where(x => x.p.Snap == snap && x.p.Channel.Split('/').Length == 2) // track/risk, not branches
            .Select(x => (Track: x.p.Channel.Split('/')[0], Risk: x.p.Channel.Split('/')[1], x.p.Version, x.At)).ToList();
        var edge = points.Where(p => p.Risk == "edge").GroupBy(p => (p.Track, p.Version)).ToDictionary(g => g.Key, g => g.Min(p => p.At));
        return [.. points.Where(p => p.Risk == "stable").GroupBy(p => (p.Track, p.Version))
            .Select(g => (g.Key, Stable: g.Min(p => p.At), Edge: edge.TryGetValue(g.Key, out var e) ? e : (DateTimeOffset?)null))
            .Where(x => x.Edge < x.Stable)
            .GroupBy(x => (Day: Day(x.Stable), x.Key.Track), x => (x.Stable - x.Edge!.Value).TotalDays)
            .Select(g => (g.Key.Day, g.Key.Track, g.Max())).OrderBy(x => x.Item1)];
    }

    public static (DateOnly Day, int Bugs)[] OpenBugs(IEnumerable<Snapshot> snapshots, string source) =>
        [.. snapshots.OrderBy(s => s.At)
            .Select(s => (s.At, Bugs: s.Archive.FirstOrDefault(a => a.Source == source && a.OpenBugs is not null)?.OpenBugs))
            .Where(x => x.Bugs is not null).GroupBy(x => Day(x.At)).Select(g => (g.Key, g.Last().Bugs!.Value))];
}
