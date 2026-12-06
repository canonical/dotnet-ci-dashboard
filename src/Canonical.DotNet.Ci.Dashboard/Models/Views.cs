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
