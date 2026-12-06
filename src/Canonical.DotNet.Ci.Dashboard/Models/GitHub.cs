namespace Canonical.DotNet.Ci.Dashboard.Models;

// GitHub REST API shapes. Property names map via the snake_case policy in GitHubClient.

public record WorkflowRun(
    long Id, string Name, string Status, string? Conclusion, string Event, string HeadSha, string HeadBranch,
    int RunNumber, int RunAttempt, DateTime CreatedAt, DateTime UpdatedAt, DateTime? RunStartedAt, string HtmlUrl)
{
    public TimeSpan? Duration => RunStartedAt is { } start ? UpdatedAt - start : null;
}

public record WorkflowJob(
    long Id, string Name, string Status, string? Conclusion, int RunAttempt, DateTime? StartedAt, DateTime? CompletedAt,
    string HtmlUrl, string? RunnerName, List<WorkflowJobStep>? Steps)
{
    public TimeSpan? Duration => StartedAt is { } s && CompletedAt is { } c ? c - s : null;
}

public record WorkflowJobStep(string Name, string Status, string? Conclusion, int Number);

public record WorkflowArtifact(long Id, string Name, long SizeInBytes, bool Expired, DateTime CreatedAt);

public record Workflow(long Id, string Name, string Path, string State);

public record WorkflowRunsResponse(List<WorkflowRun> WorkflowRuns);
public record WorkflowJobsResponse(int TotalCount, List<WorkflowJob> Jobs);
public record WorkflowArtifactsResponse(List<WorkflowArtifact> Artifacts);
public record WorkflowsResponse(List<Workflow> Workflows);

public record GitHubRelease(string TagName, string? Name, DateTime PublishedAt, string HtmlUrl);

public record GitHubCommit(string Sha, string HtmlUrl, CommitDetails Commit)
{
    public string ShortSha => Sha.Length > 7 ? Sha[..7] : Sha;
}

public record CommitDetails(string Message, CommitAuthor Author);
public record CommitAuthor(string Name, DateTime Date);
