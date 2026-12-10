using System.Text.RegularExpressions;
using Canonical.DotNet.Ci.Dashboard.Models;

namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>Pure functions turning GitHub jobs/artifacts into a version × release matrix.</summary>
public static class MatrixBuilder
{
    public static (string Version, string Release)? ParseJob(
        StageOptions stage, string jobName, string? mainVersion, bool majorVersionOnly, UbuntuReleases ubuntu)
    {
        var m = Regex.Match(jobName, stage.JobPattern);
        if (!m.Success) return null;
        return (NormaliseVersion(m.Groups["version"].Value, mainVersion, majorVersionOnly), ubuntu.ToCodename(m.Groups["release"].Value));
    }

    /// <summary>"main" → mainVersion; otherwise unchanged, or with majorVersionOnly "release/10.0.1xx", "v8.0.134", "dotnet10" → first integer.</summary>
    public static string NormaliseVersion(string raw, string? mainVersion, bool majorVersionOnly)
    {
        if (raw == "main" && mainVersion is not null) return mainVersion;
        if (!majorVersionOnly) return raw;
        var m = Regex.Match(raw, @"\d+");
        return m.Success ? m.Value : raw;
    }

    public static PipelineRunView Build(
        PipelineOptions p, WorkflowRun run, IReadOnlyList<WorkflowJob> jobs,
        IReadOnlyList<WorkflowArtifact> artifacts, UbuntuReleases ubuntu,
        IReadOnlyList<WorkflowRun> recentRuns, ILogger? log = null)
    {
        var matched = new List<(string V, string R, int StageIndex, WorkflowJob Job)>();
        foreach (var job in jobs)
        {
            var hit = p.Stages.Select((s, i) => (i, key: ParseJob(s, job.Name, p.MainVersion, p.MajorVersionOnly, ubuntu)))
                .FirstOrDefault(x => x.key is not null);
            if (hit.key is { } k) matched.Add((k.Version, k.Release, hit.i, job));
            else log?.LogDebug("Pipeline {Slug}: job '{Job}' matches no stage", p.Slug, job.Name);
        }

        var cells = matched
            .GroupBy(m => (m.V, m.R))
            .ToDictionary(g => g.Key, g => new MatrixCell(g.Key.V, g.Key.R, g
                .GroupBy(m => m.StageIndex)
                .OrderBy(s => s.Key)
                .Select(s => Stage(p, p.Stages[s.Key], run, s.Select(x => x.Job), g.Key, artifacts))
                .ToList()));

        return new PipelineRunView(run, SortVersions(cells.Keys.Select(k => k.V)),
            SortReleases(cells.Keys.Select(k => k.R), ubuntu), cells, recentRuns);
    }

    static StageResult Stage(PipelineOptions p, StageOptions s, WorkflowRun run,
        IEnumerable<WorkflowJob> attempts, (string V, string R) key, IReadOnlyList<WorkflowArtifact> artifacts)
    {
        var ordered = attempts.OrderByDescending(j => j.RunAttempt).ToList();
        var current = ordered[0];
        // filter=all repeats jobs that were not re-run in later attempts; keep only real retries.
        var previous = ordered.Skip(1)
            .Where(j => j.CompletedAt != current.CompletedAt || j.Conclusion != current.Conclusion)
            .Reverse().DistinctBy(j => (j.CompletedAt, j.Conclusion)).Reverse()
            .ToList();

        var firstFailed = current.Steps?.FirstOrDefault(st => st.Conclusion == "failure")?.Name;
        var blocked = current.Conclusion == "failure" && firstFailed is not null && p.BlockedSteps.Contains(firstFailed);

        return new StageResult(s.Name, current.Status, current.Conclusion, blocked, current, previous,
            MatchArtifact(s.Artifact, key, run.Id, current, artifacts) is { } a ? [a] : []);
    }

    /// <summary>Exact template match; with duplicates (re-runs), the newest one created by the time the job finished.</summary>
    public static WorkflowArtifact? MatchArtifact(string? template, (string V, string R) key, long runId,
        WorkflowJob job, IReadOnlyList<WorkflowArtifact> artifacts)
    {
        if (template is null) return null;
        var name = template.Replace("{v}", key.V).Replace("{codename}", key.R).Replace("{run}", runId.ToString());
        return artifacts
            .Where(a => a.Name == name && (job.CompletedAt is null || a.CreatedAt <= job.CompletedAt))
            .MaxBy(a => a.CreatedAt);
    }

    /// <summary>One of failure, blocked, cancelled, in_progress, success, skipped.</summary>
    public static string Outcome(string? status, string? conclusion, bool blocked) =>
        blocked ? "blocked"
        : status is not null && status != "completed" ? "in_progress"
        : conclusion switch
        {
            "success" => "success",
            "cancelled" => "cancelled",
            "skipped" or "neutral" => "skipped",
            _ => "failure",
        };

    static readonly string[] Severity = ["skipped", "success", "in_progress", "cancelled", "blocked", "failure"];

    /// <summary>Worst stage outcome: failure > blocked > cancelled > in_progress > success.</summary>
    public static string? CellOutcome(MatrixCell c) => c.Stages
        .Select(s => Outcome(s.Status, s.Conclusion, s.Blocked))
        .MaxBy(o => Array.IndexOf(Severity, o));

    public static TimeSpan? CellDuration(MatrixCell c)
    {
        var spans = c.Stages.Where(s => s.Job is { StartedAt: not null, CompletedAt: not null })
            .Select(s => s.Job.CompletedAt!.Value - s.Job.StartedAt!.Value).ToList();
        return spans.Count == 0 ? null : spans.Aggregate(TimeSpan.Zero, (a, b) => a + b);
    }

    /// <param name="runs">Newest first, each with its latest-attempt jobs.</param>
    public static HistoryView Summarise(PipelineOptions p, IReadOnlyList<(WorkflowRun Run, IReadOnlyList<WorkflowJob> Jobs)> runs, UbuntuReleases ubuntu)
    {
        var views = runs.Select(r => Build(p, r.Run, r.Jobs, [], ubuntu, [])).ToList();
        var allKeys = views.SelectMany(v => v.Cells.Keys).Distinct().ToList();
        var versions = SortVersions(allKeys.Select(k => k.V));
        var releases = SortReleases(allKeys.Select(k => k.R), ubuntu);
        var keys = allKeys.OrderBy(k => versions.IndexOf(k.V)).ThenBy(k => releases.IndexOf(k.R)).ToList();

        return new HistoryView(runs.Select(r => r.Run).ToList(), keys,
            keys.ToDictionary(k => k, k => (IReadOnlyList<string?>)views
                .Select(v => v.Cells.TryGetValue(k, out var c) ? CellOutcome(c) : null).ToList()),
            keys.ToDictionary(k => k, k => (IReadOnlyList<TimeSpan?>)views
                .Select(v => v.Cells.TryGetValue(k, out var c) ? CellDuration(c) : null).ToList()));
    }

    /// <summary>Numeric ("11", "3.12", "1.23.4") newest first, then other channels ("nightly") in ordinal order.</summary>
    public static List<string> SortVersions(IEnumerable<string> versions) => versions.Distinct()
        .OrderByDescending(v => int.TryParse(v, out var n) && n >= 0 ? new Version(n, 0) : Version.TryParse(v, out var x) ? x : null)
        .ThenBy(v => v, StringComparer.Ordinal).ToList();

    static List<string> SortReleases(IEnumerable<string> releases, UbuntuReleases ubuntu) => releases.Distinct()
        .OrderByDescending(ubuntu.Rank).ThenBy(r => r).ToList();
}
