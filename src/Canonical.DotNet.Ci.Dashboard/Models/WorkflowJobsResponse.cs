using System.Text.Json.Serialization;

namespace Canonical.DotNet.Ci.Dashboard.Models;

public class WorkflowJobsResponse
{
    [JsonPropertyName("total_count")]
    public int TotalCount { get; set; }

    [JsonPropertyName("jobs")]
    public List<WorkflowJob> Jobs { get; set; } = new();
}
