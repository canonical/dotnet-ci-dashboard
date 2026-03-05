namespace Canonical.DotNet.Ci.Dashboard.Models;

public class BuildResult
{
    public string UbuntuVersion { get; set; } = string.Empty;
    public string DotNetVersion { get; set; } = string.Empty;
    public BuildStatus Status { get; set; }
    public TimeSpan? Duration { get; set; }
    public string LogUrl { get; set; } = string.Empty;
    public long JobId { get; set; }
    public string? ArtifactUrl { get; set; }
    public bool ArtifactExpired { get; set; }
    public long ArtifactSizeInBytes { get; set; }
    public List<JobAttempt> PreviousAttempts { get; set; } = new();
    public int TotalAttempts => PreviousAttempts.Count + 1;
}

public enum BuildStatus
{
    Unknown,
    Queued,
    InProgress,
    Success,
    Failure,
    Cancelled,
    Skipped
}

public class DashboardData
{
    public WorkflowRun? LatestRun { get; set; }
    public List<BuildResult> BuildResults { get; set; } = new();
    public DateTime LastUpdated { get; set; }
    public string? ErrorMessage { get; set; }
}
