using Canonical.DotNet.Ci.Dashboard.Models;

namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>Traffic-light signals for a snap. Pure, so the rules are unit tested with a fixed clock.</summary>
public static class SnapHealth
{
    public const int PromotionLagDays = 14;
    public const int FreshOkDays = 90;
    public const int FreshWarnDays = 180;

    /// <param name="runs">Latest non-PR run per workflow path of the snap repo.</param>
    /// <param name="releases">Upstream releases, newest first; null when they could not be read (the caller reports that).</param>
    public static IReadOnlyList<SnapSignal> Evaluate(
        SnapOptions s, SnapStoreView store, IReadOnlyList<WorkflowRun> runs, IReadOnlyList<Release>? releases, DateTimeOffset now,
        IReadOnlyList<StreamView>? streams = null)
    {
        var workflows = s.Workflows.Concat(s.Streams.Select(x => x.Workflow)).ToList();
        var tracked = workflows.Count == 0 ? runs : runs.Where(r => workflows.Any(w => r.Path == $".github/workflows/{w}")).ToList();
        var signals = new List<SnapSignal> { Build(tracked) };
        if (streams is { Count: > 0 })
        {
            // Each stream is its own track: Promotion and Freshness look at the stream channels, not one snap's map.
            var channels = streams.SelectMany(x => x.Channels.Select(c => c with { Track = x.Stream.Title })).ToList();
            signals.Add(StreamUpstream(streams));
            // Stream versions are all semver, so stable != edge within the lag is a real pending promotion (blue, not green).
            var pending = streams.Where(x => x.Stable is not null && x.Edge is not null && x.Stable.Version != x.Edge.Version)
                .Select(x => $"{x.Stream.Title}: edge {x.Edge!.Version} vs stable {x.Stable!.Version}").ToList();
            var promotion = Promotion(channels);
            signals.Add(promotion.Level == Signal.Ok && pending.Count > 0
                ? new("Promotion", Signal.Info, $"Awaiting promotion ({string.Join("; ", pending)})") : promotion);
            signals.Add(Freshness(channels.Count == 0 ? null : channels.Max(c => c.CreatedAt), now));
            return signals;
        }
        if (s.Upstream is not "" && releases is not null)
            signals.Add(Upstream(store.Latest.Stable?.Version, releases, s.TrackPrereleases));
        signals.Add(Promotion(store.Channels));
        signals.Add(Freshness(store.Channels.Count == 0 ? null : store.Channels.Max(c => c.CreatedAt), now));
        return signals;
    }

    /// <summary>Content snaps group: Build over the supported workflows, Freshness of the stalest supported snap.</summary>
    public static IReadOnlyList<SnapSignal> EvaluateContent(
        ContentSnapsOptions c, IReadOnlyList<ContentVersion> versions, IReadOnlyDictionary<string, SnapStoreView?> store,
        IReadOnlyDictionary<string, WorkflowRun> runs, DateTimeOffset now)
    {
        var supported = versions.Where(v => v.Supported).ToList();
        var tracked = supported.Select(v => runs.GetValueOrDefault($".github/workflows/{v.Workflow}")).OfType<WorkflowRun>().ToList();
        var stalest = supported
            .SelectMany(v => c.Kinds.Select(k => ContentSnapsOptions.SnapName(k, v)))
            .Where(n => store.GetValueOrDefault(n) is { Channels.Count: > 0 })
            .Select(n => (Name: n, Last: store[n]!.Channels.Max(ch => ch.CreatedAt)))
            .OrderBy(x => x.Last)
            .FirstOrDefault();
        var fresh = Freshness(stalest.Name is null ? null : stalest.Last, now);
        return [Build(tracked), stalest.Name is null ? fresh : fresh with { Detail = $"{stalest.Name}: {fresh.Detail}" }];
    }

    static SnapSignal Build(IReadOnlyList<WorkflowRun> runs)
    {
        string Files(string outcome) => string.Join(", ", runs
            .Where(r => MatrixBuilder.Outcome(r.Status, r.Conclusion, false) == outcome).Select(r => Path.GetFileName(r.Path)));
        var (failed, cancelled) = (Files("failure"), Files("cancelled"));
        return runs.Count == 0 ? new("Build", Signal.Info, "No recent runs")
            : failed is not "" ? new("Build", Signal.Fail, $"Failing: {failed}")
            : cancelled is not "" ? new("Build", Signal.Warn, $"Cancelled: {cancelled}")
            : runs.Any(r => r.Status != "completed") ? new("Build", Signal.Info, "Build in progress")
            : new("Build", Signal.Ok, "Latest runs did not fail");
    }

    static SnapSignal Upstream(string? stable, IReadOnlyList<Release> releases, bool prereleases)
    {
        // Highest version, not newest date: PowerShell publishes LTS patches after newer releases.
        var newest = releases.Where(r => prereleases || !r.Prerelease)
            .OrderByDescending(r => Version.TryParse(r.TagName.TrimStart('v').Split('-', '+')[0], out var v) ? v : null)
            .ThenByDescending(r => r.PublishedAt)
            .FirstOrDefault();
        return newest is null ? new("Upstream", Signal.Info, "No upstream releases")
            : SnapService.IsPublishedRelease(newest.TagName, stable) ? new("Upstream", Signal.Ok, $"Stable is upstream {newest.TagName}")
            : new("Upstream", Signal.Warn, $"Stable {stable ?? "—"} behind upstream {newest.TagName}");
    }

    /// <summary>Each stream's edge (where the repo publishes new upstream builds) matches its Microsoft buildinfo.</summary>
    static SnapSignal StreamUpstream(IReadOnlyList<StreamView> streams)
    {
        var problems = streams
            .Select(x => x.Upstream is null ? $"{x.Stream.Title}: upstream unavailable"
                : !SnapService.IsPublishedRelease(x.Upstream.ReleaseTag, x.Edge?.Version) ? $"{x.Stream.Title}: edge {x.Edge?.Version ?? "—"} behind {x.Upstream.ReleaseTag}"
                : null)
            .OfType<string>().ToList();
        return problems.Count > 0
            ? new("Upstream", Signal.Warn, string.Join("; ", problems))
            : new("Upstream", Signal.Ok, $"{string.Join(", ", streams.Select(x => x.Stream.Title))} edge match upstream");
    }

    /// <summary>Per track: edge published more than <see cref="PromotionLagDays"/> after stable with a different version.</summary>
    static SnapSignal Promotion(IReadOnlyList<SnapChannel> channels)
    {
        if (!channels.Any(c => c.Risk == "stable")) return new("Promotion", Signal.Warn, "No stable channel");
        var lagging = channels.Where(e => e.Risk == "edge")
            .Select(e => (Edge: e, Stable: channels.FirstOrDefault(c => c.Track == e.Track && c.Risk == "stable")))
            .Where(p => p.Stable is not null && p.Edge.Version != p.Stable.Version
                && p.Edge.CreatedAt - p.Stable.CreatedAt > TimeSpan.FromDays(PromotionLagDays))
            .Select(p => $"{p.Edge.Track}: edge {p.Edge.Version} vs stable {p.Stable!.Version}")
            .ToList();
        return lagging.Count > 0
            ? new("Promotion", Signal.Warn, $"Edge not promoted for over {PromotionLagDays} days ({string.Join("; ", lagging)})")
            : new("Promotion", Signal.Ok, "Stable keeps up with edge");
    }

    static SnapSignal Freshness(DateTimeOffset? last, DateTimeOffset now)
    {
        if (last is null) return new("Freshness", Signal.Fail, "Never published");
        var days = (now - last.Value).TotalDays;
        var detail = $"Last published {Format.Ago(last, now)}";
        return new("Freshness", days <= FreshOkDays ? Signal.Ok : days <= FreshWarnDays ? Signal.Warn : Signal.Fail, detail);
    }
}
