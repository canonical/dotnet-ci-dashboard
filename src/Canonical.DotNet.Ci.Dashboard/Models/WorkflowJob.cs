using System.Text.Json.Serialization;

namespace Canonical.DotNet.Ci.Dashboard.Models;

public class WorkflowJob
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("conclusion")]
    public string? Conclusion { get; set; }

    [JsonPropertyName("started_at")]
    public DateTime? StartedAt { get; set; }

    [JsonPropertyName("completed_at")]
    public DateTime? CompletedAt { get; set; }

    [JsonPropertyName("html_url")]
    public string HtmlUrl { get; set; } = string.Empty;

    [JsonPropertyName("steps")]
    public List<WorkflowJobStep> Steps { get; set; } = new();

    [JsonPropertyName("run_attempt")]
    public int RunAttempt { get; set; }
}
