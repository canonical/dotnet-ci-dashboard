using System.Text.Json;
using System.Text.RegularExpressions;
using Canonical.DotNet.Ci.Dashboard.Models;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Services;

public class GitHubActionsService
{
    private readonly HttpClient _httpClient;
    private readonly GitHubSettings _settings;
    private readonly ILogger<GitHubActionsService> _logger;

    public GitHubActionsService(
        HttpClient httpClient,
        IOptions<GitHubSettings> settings,
        ILogger<GitHubActionsService> logger)
    {
        _httpClient = httpClient;
        _settings = settings.Value;
        _logger = logger;

        _httpClient.BaseAddress = new Uri("https://api.github.com/");
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "DotNet-CI-Dashboard");
        _httpClient.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");

        // Add authentication if token is provided
        if (!string.IsNullOrEmpty(_settings.Token))
        {
            _httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {_settings.Token}");
            _logger.LogInformation("GitHub API configured with authentication token");
        }
        else
        {
            _logger.LogWarning("GitHub API configured without authentication - subject to rate limits (60 req/hour)");
        }
    }

    public async Task<WorkflowRun?> GetLatestWorkflowRunAsync()
    {
        try
        {
            // Remove status filter to get the latest run regardless of whether it's completed or in progress
            var url = $"repos/{_settings.Owner}/{_settings.Repository}/actions/workflows/{_settings.WorkflowFileName}/runs?per_page=1";

            _logger.LogInformation("Fetching latest workflow run from: {Url}", url);

            var response = await _httpClient.GetAsync(url);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync();
            var runsResponse = JsonSerializer.Deserialize<WorkflowRunsResponse>(content);

            return runsResponse?.WorkflowRuns.FirstOrDefault();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching latest workflow run");
            throw;
        }
    }

    public async Task<List<WorkflowJob>> GetWorkflowJobsAsync(long runId)
    {
        try
        {
            var url = $"repos/{_settings.Owner}/{_settings.Repository}/actions/runs/{runId}/jobs?per_page=100";

            _logger.LogInformation("Fetching jobs for run {RunId}", runId);

            var response = await _httpClient.GetAsync(url);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync();
            var jobsResponse = JsonSerializer.Deserialize<WorkflowJobsResponse>(content);

            return jobsResponse?.Jobs ?? new List<WorkflowJob>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching workflow jobs for run {RunId}", runId);
            throw;
        }
    }

    public BuildResult ParseJobToBuildResult(WorkflowJob job, List<WorkflowArtifact> artifacts, long runId)
    {
        var (ubuntuVersion, branchName) = ParseJobName(job.Name);

        // Find the "Build .NET" step to get the actual build status
        // This is important because the workflow has continue-on-error: true,
        // which means the job will report success even if the build step fails.
        // By checking the step's conclusion, we get the real build result.
        var buildStep = job.Steps.FirstOrDefault(s => s.Name == "Build .NET");
        var actualConclusion = buildStep?.Conclusion ?? job.Conclusion;
        var actualStatus = buildStep?.Status ?? job.Status;

        var status = actualConclusion?.ToLowerInvariant() switch
        {
            "success" => BuildStatus.Success,
            "failure" => BuildStatus.Failure,
            "cancelled" => BuildStatus.Cancelled,
            "skipped" => BuildStatus.Skipped,
            null when actualStatus == "queued" => BuildStatus.Queued,
            null when actualStatus == "in_progress" => BuildStatus.InProgress,
            _ => BuildStatus.Unknown
        };

        TimeSpan? duration = null;
        if (buildStep?.StartedAt.HasValue == true && buildStep?.CompletedAt.HasValue == true)
        {
            // Use the build step's duration for accurate build time
            duration = buildStep.CompletedAt.Value - buildStep.StartedAt.Value;
        }
        else if (job.StartedAt.HasValue && job.CompletedAt.HasValue)
        {
            // Fallback to job duration if step times not available
            duration = job.CompletedAt.Value - job.StartedAt.Value;
        }

        // Find matching artifact for this build
        // Artifact name format: dotnet{version}-{ubuntu_release}-{run_id}-artifacts
        // For "main" branch, use "11" as the version
        var dotnetVersion = "";
        if (branchName == "main")
        {
            dotnetVersion = "11";
        }
        else
        {
            var dotnetVersionMatch = Regex.Match(branchName, @"(\d+)");
            dotnetVersion = dotnetVersionMatch.Success ? dotnetVersionMatch.Groups[1].Value : "";
        }

        var ubuntuRelease = GetUbuntuReleaseName(ubuntuVersion);
        var expectedArtifactName = $"dotnet{dotnetVersion}-{ubuntuRelease}-{runId}-artifacts";

        var artifact = artifacts.FirstOrDefault(a => a.Name == expectedArtifactName);

        // Construct the web URL for artifact instead of API URL to avoid rate limits
        // Format: https://github.com/{owner}/{repo}/actions/runs/{run_id}/artifacts/{artifact_id}
        string? artifactUrl = null;
        bool artifactExpired = true;
        long artifactSizeInBytes = 0;

        if (artifact != null)
        {
            artifactUrl = $"https://github.com/{_settings.Owner}/{_settings.Repository}/actions/runs/{runId}/artifacts/{artifact.Id}";
            artifactExpired = artifact.Expired;
            artifactSizeInBytes = artifact.SizeInBytes;
        }

        return new BuildResult
        {
            UbuntuVersion = ubuntuVersion,
            DotNetVersion = branchName,
            Status = status,
            Duration = duration,
            LogUrl = job.HtmlUrl,
            JobId = job.Id,
            ArtifactUrl = artifactUrl,
            ArtifactExpired = artifactExpired,
            ArtifactSizeInBytes = artifactSizeInBytes
        };
    }

    private string GetUbuntuReleaseName(string ubuntuVersion)
    {
        // Parse Ubuntu release information from system file
        const string ubuntuCsvPath = "/usr/share/distro-info/ubuntu.csv";

        try
        {
            if (!File.Exists(ubuntuCsvPath))
            {
                _logger.LogWarning("Ubuntu distro info file not found at {Path}", ubuntuCsvPath);
                return "unknown";
            }

            var lines = File.ReadAllLines(ubuntuCsvPath);
            foreach (var line in lines.Skip(1)) // Skip header
            {
                var parts = line.Split(',');
                if (parts.Length >= 3)
                {
                    var version = parts[0].Replace(" LTS", "").Trim();
                    var codename = parts[2].Trim();

                    if (version == ubuntuVersion)
                    {
                        return codename;
                    }
                }
            }

            _logger.LogWarning("Ubuntu version {Version} not found in distro info", ubuntuVersion);
            return "unknown";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parsing Ubuntu distro info file");
            return "unknown";
        }
    }

    private (string UbuntuVersion, string BranchName) ParseJobName(string jobName)
    {
        var ubuntuMatch = Regex.Match(jobName, @"ubuntu:(\d+\.\d+)");
        var ubuntuVersion = ubuntuMatch.Success ? ubuntuMatch.Groups[1].Value : "Unknown";

        // Extract branch name directly from job name
        // Job name format: "build (docker.io/library/ubuntu:22.04, release/8.0.1xx)"
        var branchMatch = Regex.Match(jobName, @",\s*([^)]+)\)");
        var branchName = branchMatch.Success ? branchMatch.Groups[1].Value : "Unknown";

        return (ubuntuVersion, branchName);
    }

    public async Task<List<WorkflowArtifact>> GetWorkflowArtifactsAsync(long runId)
    {
        try
        {
            var url = $"repos/{_settings.Owner}/{_settings.Repository}/actions/runs/{runId}/artifacts?per_page=100";

            _logger.LogInformation("Fetching artifacts for run {RunId}", runId);

            var response = await _httpClient.GetAsync(url);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync();
            var artifactsResponse = JsonSerializer.Deserialize<WorkflowArtifactsResponse>(content);

            return artifactsResponse?.Artifacts ?? new List<WorkflowArtifact>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching artifacts for run {RunId}", runId);
            return new List<WorkflowArtifact>();
        }
    }

    public async Task<DashboardData> GetDashboardDataAsync()
    {
        var dashboardData = new DashboardData
        {
            LastUpdated = DateTime.UtcNow
        };

        try
        {
            var latestRun = await GetLatestWorkflowRunAsync();
            if (latestRun == null)
            {
                dashboardData.ErrorMessage = "No workflow runs found.";
                return dashboardData;
            }

            dashboardData.LatestRun = latestRun;

            var jobs = await GetWorkflowJobsAsync(latestRun.Id);
            var artifacts = await GetWorkflowArtifactsAsync(latestRun.Id);

            dashboardData.BuildResults = jobs
                .Where(j => j.Name.StartsWith("build"))
                .Select(j => ParseJobToBuildResult(j, artifacts, latestRun.Id))
                .OrderBy(r => r.DotNetVersion)
                .ThenBy(r => r.UbuntuVersion)
                .ToList();

            return dashboardData;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting dashboard data");
            dashboardData.ErrorMessage = $"Error: {ex.Message}";
            return dashboardData;
        }
    }
}

public class GitHubSettings
{
    public string Owner { get; set; } = string.Empty;
    public string Repository { get; set; } = string.Empty;
    public string WorkflowFileName { get; set; } = string.Empty;
    public string? Token { get; set; }
}
