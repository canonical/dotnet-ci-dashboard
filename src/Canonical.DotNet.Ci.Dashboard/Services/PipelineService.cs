using System.Text.RegularExpressions;
using Canonical.DotNet.Ci.Dashboard.Models;

namespace Canonical.DotNet.Ci.Dashboard.Services;

public enum StageStatus { Success, Failure, Blocked, Cancelled, Skipped, Running, Queued, Unknown }

/// <summary>Where a job sits in the matrix: stage, .NET major version and Ubuntu series.</summary>
public record JobKey(string Stage, string Version, string Series, string? SourceRef);

public record StageResult(
    string Stage, WorkflowJob Job, StageStatus Status, string? FailedStep,
    WorkflowArtifact? Artifact, string? ArtifactUrl, List<StageResult> PreviousAttempts);

public record PipelineRow(string Version, string? SourceRef, Dictionary<string, List<StageResult>> Cells);

public record PipelineView(
    PipelineSettings Settings, WorkflowRun? Run, List<WorkflowRun> RecentRuns,
    List<string> Series, List<PipelineRow> Rows, List<WorkflowJob> UnmatchedJobs, TimeSpan? Duration = null);

/// <summary>Turns one workflow run into a .NET version × Ubuntu series matrix of stage results.</summary>
public class PipelineService(GitHubClient gh)
{
    public async Task<PipelineView> GetAsync(PipelineSettings p, long? runId)
    {
        var runs = (await gh.GetAsync<WorkflowRunsResponse>(
            $"repos/{p.Repository}/actions/workflows/{p.Workflow}/runs?per_page=15")).WorkflowRuns;
        var run = runId is null
            ? runs.FirstOrDefault()
            : runs.FirstOrDefault(r => r.Id == runId) ?? await gh.GetAsync<WorkflowRun>($"repos/{p.Repository}/actions/runs/{runId}");
        if (run is null)
            return new PipelineView(p, null, runs, [], [], []);

        var jobs = new List<WorkflowJob>();
        for (var page = 1; ; page++)
        {
            // filter=all returns the jobs of every attempt, so retries need no extra calls.
            var r = await gh.GetAsync<WorkflowJobsResponse>(
                $"repos/{p.Repository}/actions/runs/{run.Id}/jobs?filter=all&per_page=100&page={page}");
            jobs.AddRange(r.Jobs);
            if (r.Jobs.Count == 0 || jobs.Count >= r.TotalCount) break;
        }
        // shortcut: first 100 artifacts only; page like jobs above if a workflow ever uploads more.
        var artifacts = (await gh.GetAsync<WorkflowArtifactsResponse>(
            $"repos/{p.Repository}/actions/runs/{run.Id}/artifacts?per_page=100")).Artifacts;

        return Build(p, run, runs, jobs, artifacts);
    }

    public static PipelineView Build(
        PipelineSettings p, WorkflowRun run, List<WorkflowRun> runs, List<WorkflowJob> jobs, List<WorkflowArtifact> artifacts)
    {
        var results = new List<(JobKey Key, StageResult Result)>();
        var unmatched = new List<WorkflowJob>();

        foreach (var group in jobs.GroupBy(j => j.Name))
        {
            var attempts = group.OrderByDescending(j => j.RunAttempt).ToList();
            var latest = attempts[0];
            var key = ParseJob(group.Key, p);
            if (key is null)
            {
                unmatched.Add(latest);
                continue;
            }

            // A re-run copies the jobs it did not re-execute into the new attempt; keep only real retries.
            var previous = attempts.Skip(1)
                .Where(j => j.CompletedAt != latest.CompletedAt || j.Conclusion != latest.Conclusion)
                .Select(j => ToResult(p, key, j, run, artifacts, []))
                .ToList();
            results.Add((key, ToResult(p, key, latest, run, artifacts, previous)));
        }

        var stageOrder = p.Stages.Select(s => s.Name).ToList();
        var series = results.Select(r => r.Key.Series).Distinct()
            .OrderBy(s => UbuntuReleases.VersionOf(s) ?? s, StringComparer.Ordinal)
            .ToList();
        var rows = results
            .GroupBy(r => r.Key.Version)
            .OrderByDescending(g => int.TryParse(g.Key, out var v) ? v : int.MaxValue)
            .Select(g => new PipelineRow(
                g.Key,
                g.Select(r => r.Key.SourceRef).FirstOrDefault(s => s is not null),
                g.GroupBy(r => r.Key.Series).ToDictionary(
                    c => c.Key,
                    c => c.Select(r => r.Result).OrderBy(r => stageOrder.IndexOf(r.Stage)).ToList())))
            .ToList();

        // Run.updated_at moves when logs/artifacts expire, so time the run from its jobs instead.
        var started = jobs.Min(j => j.StartedAt);
        var completed = jobs.Any(j => j.CompletedAt is null) ? null : jobs.Max(j => j.CompletedAt);
        TimeSpan? duration = started is null ? null : (completed ?? DateTime.UtcNow) - started;

        return new PipelineView(p, run, runs, series, rows, unmatched, duration);
    }

    /// <summary>
    /// Parses matrix job names such as "Prepare .NET source package (24.04:noble, release/10.0.1xx)",
    /// "test-source-package (noble, dotnet10)", "build (docker.io/library/ubuntu:22.04, main)" or "test (docker.io/library/ubuntu:22.04, 8)".
    /// </summary>
    public static JobKey? ParseJob(string name, PipelineSettings p)
    {
        var stage = p.Stages.FirstOrDefault(s => name.StartsWith(s.JobPrefix + " (", StringComparison.Ordinal));
        if (stage is null || !name.EndsWith(')'))
            return null;

        string? version = null, series = null, sourceRef = null;
        foreach (var arg in name[(stage.JobPrefix.Length + 2)..^1].Split(", "))
        {
            Match m;
            if ((m = Regex.Match(arg, @"ubuntu:(\d+\.\d+)$")).Success)
                series = UbuntuReleases.SeriesOf(m.Groups[1].Value) ?? m.Groups[1].Value;
            else if ((m = Regex.Match(arg, @"^\d+\.\d+:([a-z]+)$")).Success)
                series = m.Groups[1].Value;
            else if ((m = Regex.Match(arg, @"^dotnet(\d+)$")).Success)
                version = m.Groups[1].Value;
            else if ((m = Regex.Match(arg, @"^(?:release/|v)(\d+)\.")).Success)
                (version, sourceRef) = (m.Groups[1].Value, arg);
            else if (arg == "main")
                (version, sourceRef) = (p.MainVersion ?? "main", arg);
            else if (Regex.IsMatch(arg, @"^\d+$"))
                version = arg;
            else if (Regex.IsMatch(arg, @"^[a-z]+$"))
                series = arg;
        }

        return version is null || series is null ? null : new JobKey(stage.Name, version, series, sourceRef);
    }

    public static (StageStatus Status, string? FailedStep) GetStatus(WorkflowJob job, PipelineSettings p)
    {
        var failedStep = job.Steps?.FirstOrDefault(s => s.Conclusion == "failure")?.Name;
        var status = job.Status switch
        {
            "completed" => job.Conclusion switch
            {
                "success" => StageStatus.Success,
                "failure" when failedStep is not null && p.BlockedSteps.Contains(failedStep) => StageStatus.Blocked,
                "failure" or "timed_out" => StageStatus.Failure,
                "cancelled" => StageStatus.Cancelled,
                "skipped" => StageStatus.Skipped,
                _ => StageStatus.Unknown,
            },
            "in_progress" => StageStatus.Running,
            "queued" or "waiting" or "pending" or "requested" => StageStatus.Queued,
            _ => StageStatus.Unknown,
        };
        return (status, failedStep);
    }

    /// <summary>The artifact this job uploaded: name from the stage template, created while the job ran.</summary>
    public static WorkflowArtifact? FindArtifact(StageSettings stage, JobKey key, WorkflowJob job, long runId, List<WorkflowArtifact> artifacts)
    {
        if (stage.Artifact is null || job.StartedAt is not { } started)
            return null;
        var name = stage.Artifact
            .Replace("{v}", key.Version)
            .Replace("{codename}", key.Series)
            .Replace("{run}", runId.ToString());
        // Retried attempts upload artifacts with the same name, so match on upload time too.
        var end = (job.CompletedAt ?? DateTime.MaxValue.AddMinutes(-1)).AddMinutes(1);
        return artifacts.Where(a => a.Name == name && a.CreatedAt >= started && a.CreatedAt <= end)
            .MaxBy(a => a.CreatedAt);
    }

    private static StageResult ToResult(
        PipelineSettings p, JobKey key, WorkflowJob job, WorkflowRun run, List<WorkflowArtifact> artifacts, List<StageResult> previous)
    {
        var (status, failedStep) = GetStatus(job, p);
        var artifact = FindArtifact(p.Stages.First(s => s.Name == key.Stage), key, job, run.Id, artifacts);
        var url = artifact is null ? null : $"https://github.com/{p.Repository}/actions/runs/{run.Id}/artifacts/{artifact.Id}";
        return new StageResult(key.Stage, job, status, failedStep, artifact, url, previous);
    }
}
