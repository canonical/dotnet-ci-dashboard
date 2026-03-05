using Canonical.DotNet.Ci.Dashboard.Models;

namespace Canonical.DotNet.Ci.Dashboard.Services;

public class MSBuildViewerService
{
    private readonly GitHubReposService _gitHubRepos;
    private readonly SnapStoreService _snapStore;
    private const string UpstreamOwner = "KirillOsenkov";
    private const string UpstreamRepo = "MSBuildStructuredLog";
    private const string SnapRepoOwner = "canonical";
    private const string SnapRepoName = "dotnet-msbuild-structured-log-viewer-snap";
    private const string SnapName = "msbuild-structured-log-viewer";

    public MSBuildViewerService(GitHubReposService gitHubRepos, SnapStoreService snapStore)
    {
        _gitHubRepos = gitHubRepos;
        _snapStore = snapStore;
    }

    public Task<List<GitHubRelease>> GetLatestReleasesAsync(int count = 10)
    {
        return _gitHubRepos.GetReleasesAsync(UpstreamOwner, UpstreamRepo, count);
    }

    public Task<List<GitHubCommit>> GetLatestCommitsAsync(int count = 10)
    {
        return _gitHubRepos.GetCommitsAsync(UpstreamOwner, UpstreamRepo, "main", count);
    }

    public Task<SnapStoreInfo> GetSnapStoreInfoAsync()
    {
        return _snapStore.GetSnapInfoAsync(SnapName);
    }

    public Task<List<GitHubWorkflow>> GetSnapWorkflowsAsync()
    {
        return _gitHubRepos.GetWorkflowsAsync(SnapRepoOwner, SnapRepoName);
    }

    public Task<List<GitHubWorkflowRun>> GetWorkflowRunsAsync(long workflowId, int count = 10)
    {
        return _gitHubRepos.GetWorkflowRunsAsync(SnapRepoOwner, SnapRepoName, workflowId, count);
    }

    public Task<List<GitHubWorkflowJob>> GetWorkflowRunJobsAsync(long runId)
    {
        return _gitHubRepos.GetWorkflowRunJobsAsync(SnapRepoOwner, SnapRepoName, runId);
    }
}
