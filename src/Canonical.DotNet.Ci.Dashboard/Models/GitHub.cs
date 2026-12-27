namespace Canonical.DotNet.Ci.Dashboard.Models;

// Deserialised with JsonNamingPolicy.SnakeCaseLower (see GitHubClient.Json).

public record WorkflowRun(
    long Id, int RunNumber, int RunAttempt, string Status, string? Conclusion, string Event,
    string HeadSha, string? HeadBranch, string HtmlUrl, string? Path,
    DateTimeOffset CreatedAt, DateTimeOffset? RunStartedAt, DateTimeOffset UpdatedAt);

public record WorkflowJob(
    long Id, int RunAttempt, string Name, string Status, string? Conclusion,
    DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, string HtmlUrl, List<JobStep>? Steps);

public record JobStep(
    string Name, string Status, string? Conclusion, int Number,
    DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt);

public record WorkflowArtifact(long Id, string Name, long SizeInBytes, DateTimeOffset CreatedAt, bool Expired);

public record Release(string TagName, string? Name, string HtmlUrl, DateTimeOffset? PublishedAt, bool Prerelease);

public record GitCommit(string Sha, string HtmlUrl, CommitDetail Commit);
public record CommitDetail(string Message, CommitAuthor? Author);
public record CommitAuthor(string Name, DateTimeOffset Date);

public record Workflow(long Id, string Name, string Path, string State);

public interface IPaged<T>
{
    int TotalCount { get; }
    IReadOnlyList<T> Items { get; }
}

public record RunList(int TotalCount, List<WorkflowRun> WorkflowRuns) : IPaged<WorkflowRun>
{
    public IReadOnlyList<WorkflowRun> Items => WorkflowRuns;
}

public record JobList(int TotalCount, List<WorkflowJob> Jobs) : IPaged<WorkflowJob>
{
    public IReadOnlyList<WorkflowJob> Items => Jobs;
}

public record ArtifactList(int TotalCount, List<WorkflowArtifact> Artifacts) : IPaged<WorkflowArtifact>
{
    public IReadOnlyList<WorkflowArtifact> Items => Artifacts;
}

public record WorkflowList(int TotalCount, List<Workflow> Workflows);

public record RepoInfo(int OpenIssuesCount);
public record SearchCount(int TotalCount);
public record RepoContent(string Name, string Type, string? DownloadUrl = null);
