using Canonical.DotNet.Ci.Dashboard.Models;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Services;

public class GitHubReposService
{
    private readonly HttpClient _httpClient;
    private readonly GitHubSettings _settings;

    public GitHubReposService(HttpClient httpClient, IOptions<GitHubSettings> settings)
    {
        _httpClient = httpClient;
        _settings = settings.Value;

        _httpClient.BaseAddress = new Uri("https://api.github.com/");
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "DotNet-CI-Dashboard");
        _httpClient.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");

        // Add authentication if token is provided
        if (!string.IsNullOrEmpty(_settings.Token))
        {
            _httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {_settings.Token}");
        }
    }

    public async Task<List<GitHubRelease>> GetReleasesAsync(string owner, string repo, int count = 10)
    {
        try
        {
            var url = $"repos/{owner}/{repo}/releases?per_page={count}";
            var releases = await _httpClient.GetFromJsonAsync<List<GitHubRelease>>(url);
            return releases ?? new List<GitHubRelease>();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error fetching releases from {owner}/{repo}: {ex.Message}");
            return new List<GitHubRelease>();
        }
    }

    public async Task<List<GitHubCommit>> GetCommitsAsync(string owner, string repo, string branch = "master", int count = 10)
    {
        try
        {
            var url = $"repos/{owner}/{repo}/commits?sha={branch}&per_page={count}";
            var commits = await _httpClient.GetFromJsonAsync<List<GitHubCommit>>(url);
            return commits ?? new List<GitHubCommit>();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error fetching commits from {owner}/{repo}: {ex.Message}");
            return new List<GitHubCommit>();
        }
    }

    public async Task<List<GitHubWorkflow>> GetWorkflowsAsync(string owner, string repo)
    {
        try
        {
            var url = $"repos/{owner}/{repo}/actions/workflows";
            var response = await _httpClient.GetFromJsonAsync<GitHubWorkflowsResponse>(url);
            return response?.Workflows ?? new List<GitHubWorkflow>();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error fetching workflows from {owner}/{repo}: {ex.Message}");
            return new List<GitHubWorkflow>();
        }
    }

    public async Task<List<GitHubWorkflowRun>> GetWorkflowRunsAsync(string owner, string repo, long workflowId, int count = 10)
    {
        try
        {
            var url = $"repos/{owner}/{repo}/actions/workflows/{workflowId}/runs?per_page={count}";
            var response = await _httpClient.GetFromJsonAsync<GitHubWorkflowRunsResponse>(url);
            return response?.WorkflowRuns ?? new List<GitHubWorkflowRun>();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error fetching workflow runs for workflow {workflowId} from {owner}/{repo}: {ex.Message}");
            return new List<GitHubWorkflowRun>();
        }
    }

    public async Task<List<GitHubWorkflowJob>> GetWorkflowRunJobsAsync(string owner, string repo, long runId)
    {
        try
        {
            var url = $"repos/{owner}/{repo}/actions/runs/{runId}/jobs";
            var response = await _httpClient.GetFromJsonAsync<GitHubWorkflowJobsResponse>(url);
            return response?.Jobs ?? new List<GitHubWorkflowJob>();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error fetching jobs for run {runId} from {owner}/{repo}: {ex.Message}");
            return new List<GitHubWorkflowJob>();
        }
    }
}
