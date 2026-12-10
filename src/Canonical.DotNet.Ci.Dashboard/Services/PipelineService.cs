using Canonical.DotNet.Ci.Dashboard.Models;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Services;

public class PipelineService(GitHubClient gh, UbuntuReleases ubuntu, IOptions<DashboardOptions> options, ILogger<PipelineService> log)
{
    public IReadOnlyList<PipelineOptions> Pipelines => options.Value.Pipelines;
    public int DefaultHistoryRuns => options.Value.HistoryRuns;

    public PipelineOptions? Find(string? slug) => Pipelines.FirstOrDefault(p => p.Slug == slug);

    /// <summary>Newest non-PR runs of any branch and event (push, schedule, workflow_dispatch), as the snap Build signal.</summary>
    public async Task<IReadOnlyList<WorkflowRun>> GetRecentRunsAsync(PipelineOptions p) => NonPr(
        await gh.GetAsync<RunList>($"repos/{p.Repository}/actions/workflows/{p.Workflow}/runs?per_page=10&exclude_pull_requests=true", GitHubClient.Short));

    // exclude_pull_requests only drops runs linked to a PR; pull_request_target etc. can still come back.
    static List<WorkflowRun> NonPr(RunList runs) => [.. runs.WorkflowRuns.Where(r => !r.Event.StartsWith("pull_request"))];

    /// <summary>The given run (or the latest one) as a matrix; null if the workflow has no such run.</summary>
    public async Task<PipelineRunView?> GetRunAsync(PipelineOptions p, long? runId = null)
    {
        var recent = await GetRecentRunsAsync(p);
        var run = runId is null ? recent.FirstOrDefault()
            : recent.FirstOrDefault(r => r.Id == runId)
              ?? await gh.GetAsync<WorkflowRun>($"repos/{p.Repository}/actions/runs/{runId}", GitHubClient.Short);
        // A run id from another workflow in the same repo is not this pipeline's run.
        if (run is null || run.Path?.EndsWith("/" + p.Workflow) == false) return null;
        // Run-only pipeline: no matrix, so jobs and artifacts would be unused requests.
        if (p.Stages.Count == 0) return MatrixBuilder.Build(p, run, [], [], ubuntu, recent, log);

        var (ttl, tag) = CachePolicy(run);
        var jobs = gh.GetAllPagesAsync<JobList, WorkflowJob>($"repos/{p.Repository}/actions/runs/{run.Id}/jobs?filter=all&per_page=100", ttl, tag);
        var artifacts = gh.GetAllPagesAsync<ArtifactList, WorkflowArtifact>($"repos/{p.Repository}/actions/runs/{run.Id}/artifacts?per_page=100", ttl, tag);
        return MatrixBuilder.Build(p, run, await jobs, await artifacts, ubuntu, recent, log);
    }

    public async Task<HistoryView> GetHistoryAsync(PipelineOptions p, int n)
    {
        n = Math.Clamp(n, 1, 50);
        var completed = NonPr(await gh.GetAsync<RunList>(
            $"repos/{p.Repository}/actions/workflows/{p.Workflow}/runs?per_page={n}&status=completed&exclude_pull_requests=true", GitHubClient.Short));
        var latest = (await GetRecentRunsAsync(p)).FirstOrDefault();
        List<WorkflowRun> runs = latest is { Status: not "completed" } ? [latest, .. completed.Take(n - 1)] : completed;
        if (p.Stages.Count == 0) return MatrixBuilder.Summarise(p, runs.Select(r => (r, (IReadOnlyList<WorkflowJob>)[])).ToList(), ubuntu);

        var results = new (WorkflowRun, IReadOnlyList<WorkflowJob>)[runs.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, runs.Count), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (i, _) =>
        {
            var (ttl, tag) = CachePolicy(runs[i]);
            results[i] = (runs[i], await gh.GetAllPagesAsync<JobList, WorkflowJob>(
                $"repos/{p.Repository}/actions/runs/{runs[i].Id}/jobs?filter=latest&per_page=100", ttl, tag));
        });
        return MatrixBuilder.Summarise(p, results, ubuntu);
    }

    // Completed runs never change unless re-run, which bumps updated_at (part of the key).
    static (TimeSpan, string) CachePolicy(WorkflowRun run) =>
        (run.Status == "completed" ? GitHubClient.Long : GitHubClient.Short, run.UpdatedAt.ToUnixTimeSeconds().ToString());
}
