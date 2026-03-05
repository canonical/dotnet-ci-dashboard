namespace Canonical.DotNet.Ci.Dashboard.Models;

public class JobAttempt
{
    public int AttemptNumber { get; set; }
    public BuildStatus Status { get; set; }
    public TimeSpan? Duration { get; set; }
    public string LogUrl { get; set; } = string.Empty;
    public string? ArtifactUrl { get; set; }
    public bool ArtifactExpired { get; set; }
    public long ArtifactSizeInBytes { get; set; }
}
