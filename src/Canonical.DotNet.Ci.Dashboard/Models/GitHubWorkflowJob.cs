using System.Text.Json.Serialization;

namespace Canonical.DotNet.Ci.Dashboard.Models;

public class GitHubWorkflowJob
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("conclusion")]
    public string? Conclusion { get; set; }

    [JsonPropertyName("steps")]
    public List<GitHubWorkflowStep> Steps { get; set; } = new();
}

public class GitHubWorkflowStep
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("conclusion")]
    public string? Conclusion { get; set; }

    [JsonPropertyName("number")]
    public int Number { get; set; }
}

public class GitHubWorkflowJobsResponse
{
    [JsonPropertyName("jobs")]
    public List<GitHubWorkflowJob> Jobs { get; set; } = new();
}
