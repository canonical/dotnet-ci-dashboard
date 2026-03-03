using Canonical.DotNet.Ci.Dashboard.Models;

namespace Canonical.DotNet.Ci.Dashboard.Services;

public class NetCoreDbgService
{
    private readonly GitHubReposService _gitHubRepos;
    private readonly SnapStoreService _snapStore;
    private const string UpstreamOwner = "Samsung";
    private const string UpstreamRepo = "netcoredbg";
    private const string SnapRepoOwner = "canonical";
    private const string SnapRepoName = "netcoredbg-snap";
    private const string SnapName = "netcoredbg";

    public NetCoreDbgService(GitHubReposService gitHubRepos, SnapStoreService snapStore)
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
        return _gitHubRepos.GetCommitsAsync(UpstreamOwner, UpstreamRepo, "master", count);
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
