using System.Text.Json.Serialization;

namespace Canonical.DotNet.Ci.Dashboard.Models;

public class WorkflowRunsResponse
{
    [JsonPropertyName("total_count")]
    public int TotalCount { get; set; }

    [JsonPropertyName("workflow_runs")]
    public List<WorkflowRun> WorkflowRuns { get; set; } = new();
}
