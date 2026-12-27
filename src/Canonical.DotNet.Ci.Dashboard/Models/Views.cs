using Canonical.DotNet.Ci.Dashboard.Services;

namespace Canonical.DotNet.Ci.Dashboard.Models;

public record StageResult(
    string Stage, string Status, string? Conclusion, bool Blocked, WorkflowJob Job,
    IReadOnlyList<WorkflowJob> PreviousAttempts, IReadOnlyList<WorkflowArtifact> Artifacts);

public record MatrixCell(string Version, string Release, IReadOnlyList<StageResult> Stages)
{
    public string Key => $"{Version}-{Release}";
}

public record PipelineRunView(
    WorkflowRun Run, IReadOnlyList<string> Versions, IReadOnlyList<string> Releases,
    IReadOnlyDictionary<(string V, string R), MatrixCell> Cells, IReadOnlyList<WorkflowRun> RecentRuns);

/// <summary>Outcome and Duration lists are per run, aligned with <see cref="Runs"/> (newest first); null = cell absent.</summary>
public record HistoryView(
    IReadOnlyList<WorkflowRun> Runs, IReadOnlyList<(string V, string R)> Keys,
    IReadOnlyDictionary<(string V, string R), IReadOnlyList<string?>> Outcome,
    IReadOnlyDictionary<(string V, string R), IReadOnlyList<TimeSpan?>> Duration);

public record SnapChannels(SnapRevision? Stable, SnapRevision? Edge);
public record SnapRevision(string Version, int Revision, DateTimeOffset CreatedAt, string Architecture);

public record SnapChannel(string Track, string Risk, string Version, int Revision, DateTimeOffset CreatedAt, IReadOnlyList<string> Architectures)
{
    public string Name => $"{Track}/{Risk}";
}

public record SnapStoreView(string? Summary, string? License, string? Publisher, IReadOnlyList<SnapChannel> Channels, SnapChannels Latest);

/// <summary>Ordered by severity, so the worst signal is the max.</summary>
public enum Signal { Ok, Info, Warn, Fail }

public record SnapSignal(string Name, Signal Level, string Detail);

/// <summary>Microsoft's buildinfo file: the upstream release a PowerShell stream should carry.</summary>
public record BuildInfo(string ReleaseTag, DateTimeOffset ReleaseDate);

/// <summary>A stream's <c>{Track}/stable</c> and <c>{Track}/edge</c>; Upstream is null when buildinfo could not be read (see UpstreamError).</summary>
public record StreamView(SnapStream Stream, SnapChannel? Stable, SnapChannel? Edge, BuildInfo? Upstream, string? UpstreamError, WorkflowRun? Run)
{
    public IEnumerable<SnapChannel> Channels => new[] { Stable, Edge }.OfType<SnapChannel>();
}

/// <summary>Open issues; <paramref name="IncludesPullRequests"/> when only GitHub's open_issues_count could be read.</summary>
public record IssueCount(int Count, bool IncludesPullRequests)
{
    public override string ToString() => IncludesPullRequests ? $"{Count} issues + PRs" : $"{Count}";
}

public record SnapHealthView(SnapOptions Snap, SnapStoreView Store, IReadOnlyList<SnapSignal> Signals, IssueCount? OpenIssues, IReadOnlyList<StreamView>? Streams = null)
{
    public Signal Overall => Signals.Max(s => s.Level);

    /// <summary>Newest publication on any channel (any stream channel for streamed products).</summary>
    public DateTimeOffset? LastPublished => (Streams?.SelectMany(x => x.Channels) ?? Store.Channels).Select(c => (DateTimeOffset?)c.CreatedAt).Max();
}

/// <summary>A .NET version with content snaps in the repo. Supported/phase/EOL come from Microsoft's releases index.</summary>
public record ContentVersion(string Version, bool Supported, string? SupportPhase, string? EolDate, string? Workflow);

/// <summary>Everything the content snaps pages show. Runs: newest run of each version's workflow, any event, as on GitHub.</summary>
public record ContentView(
    IReadOnlyList<ContentVersion> Versions, IReadOnlyDictionary<string, SnapStoreView?> Store, IReadOnlyDictionary<string, WorkflowRun> Runs);

/// <summary>A .NET source package from the release manifests; ArchiveBySeries maps codename to "ubuntu", "backports" or "previews". Eol when every manifest says eol.</summary>
public record UbuntuPackage(string Source, string Channel, bool Eol, string? EolDate, IReadOnlyDictionary<string, string> ArchiveBySeries);

public record UbuntuManifests(IReadOnlyList<string> Series, IReadOnlyList<UbuntuPackage> Packages);

/// <summary>A source package publication; Archive is the manifest name, Series the codename, Pocket "Release", "Updates", "Security" or "Proposed".</summary>
public record ArchivePublication(string Archive, string Series, string Pocket, string Version, DateTimeOffset Published);

/// <summary>One series of a package in its manifest archive: the highest released version, the newest -proposed upload and how they compare with upstream.</summary>
public record ArchiveSeriesView(
    string Series, string Archive, ArchivePublication? Current, ArchivePublication? Proposed, int? ProposedDays, int? LagDays, Signal Level, string Label, string Detail);

/// <summary>Upstream is null when the releases index has no such channel; OpenBugs is null for EOL packages.</summary>
public record ArchivePackageView(UbuntuPackage Package, DotNetChannel? Upstream, int? OpenBugs, IReadOnlyList<ArchiveSeriesView> Series)
{
    public Signal Overall => Series.Select(s => s.Level).DefaultIfEmpty(Signal.Info).Max();
}
