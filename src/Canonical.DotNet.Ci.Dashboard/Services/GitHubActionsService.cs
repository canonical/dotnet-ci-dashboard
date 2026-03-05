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

    public async Task<List<WorkflowJob>> GetWorkflowJobsForAttemptAsync(long runId, int attemptNumber)
    {
        try
        {
            var url = $"repos/{_settings.Owner}/{_settings.Repository}/actions/runs/{runId}/attempts/{attemptNumber}/jobs?per_page=100";

            _logger.LogInformation("Fetching jobs for run {RunId}, attempt {AttemptNumber}", runId, attemptNumber);

            var response = await _httpClient.GetAsync(url);
            response.EnsureSuccessStatusCode();

            var content = await response.Content.ReadAsStringAsync();
            var jobsResponse = JsonSerializer.Deserialize<WorkflowJobsResponse>(content);

            return jobsResponse?.Jobs ?? new List<WorkflowJob>();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching workflow jobs for run {RunId}, attempt {AttemptNumber}", runId, attemptNumber);
            return new List<WorkflowJob>();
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

        // Find matching artifact for this build attempt
        // When there are multiple artifacts with the same name (from different attempts),
        // match by finding the artifact created closest to when this job completed
        var matchingArtifacts = artifacts.Where(a => a.Name == expectedArtifactName).ToList();
        
        WorkflowArtifact? artifact = null;
        if (matchingArtifacts.Count == 1)
        {
            artifact = matchingArtifacts[0];
        }
        else if (matchingArtifacts.Count > 1 && job.CompletedAt.HasValue)
        {
            // Multiple artifacts with same name - find the one created closest to job completion
            artifact = matchingArtifacts
                .OrderBy(a => Math.Abs((a.CreatedAt - job.CompletedAt.Value).TotalSeconds))
                .First();
        }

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

            // Fetch jobs for all attempts (1 to run_attempt)
            var allJobs = new List<WorkflowJob>();
            for (int attemptNum = 1; attemptNum <= latestRun.RunAttempt; attemptNum++)
            {
                var attemptJobs = await GetWorkflowJobsForAttemptAsync(latestRun.Id, attemptNum);
                allJobs.AddRange(attemptJobs);
            }

            var artifacts = await GetWorkflowArtifactsAsync(latestRun.Id);

            // Group jobs by name (same job, different attempts have the same name)
            var jobsByName = allJobs
                .Where(j => j.Name.StartsWith("build"))
                .GroupBy(j => j.Name)
                .ToList();

            var buildResults = new List<BuildResult>();

            foreach (var jobGroup in jobsByName)
            {
                // Sort by attempt number (latest first)
                var orderedAttempts = jobGroup.OrderByDescending(j => j.RunAttempt).ToList();
                var latestAttempt = orderedAttempts.First();

                // Create build result for the latest attempt
                var buildResult = ParseJobToBuildResult(latestAttempt, artifacts, latestRun.Id);

                // Add previous attempts (if any)
                if (orderedAttempts.Count > 1)
                {
                    // Only include attempts that actually differ (different completion time or conclusion)
                    // This filters out cases where workflow was re-run but specific job wasn't re-executed
                    var actualRetries = orderedAttempts
                        .Skip(1) // Skip the latest
                        .Where(prevJob => 
                            prevJob.CompletedAt != latestAttempt.CompletedAt || 
                            prevJob.Conclusion != latestAttempt.Conclusion)
                        .OrderByDescending(j => j.RunAttempt)
                        .ToList();

                    if (actualRetries.Any())
                    {
                        buildResult.PreviousAttempts = actualRetries
                            .Select(job =>
                            {
                                var attemptResult = ParseJobToBuildResult(job, artifacts, latestRun.Id);
                                return new JobAttempt
                                {
                                    AttemptNumber = job.RunAttempt,
                                    Status = attemptResult.Status,
                                    Duration = attemptResult.Duration,
                                    LogUrl = attemptResult.LogUrl,
                                    ArtifactUrl = attemptResult.ArtifactUrl,
                                    ArtifactExpired = attemptResult.ArtifactExpired,
                                    ArtifactSizeInBytes = attemptResult.ArtifactSizeInBytes
                                };
                            })
                            .ToList();
                    }
                }

                buildResults.Add(buildResult);
            }

            dashboardData.BuildResults = buildResults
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
