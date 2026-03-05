using System.Text.Json.Serialization;

namespace Canonical.DotNet.Ci.Dashboard.Models;

public class WorkflowArtifact
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("archive_download_url")]
    public string ArchiveDownloadUrl { get; set; } = string.Empty;

    [JsonPropertyName("size_in_bytes")]
    public long SizeInBytes { get; set; }

    [JsonPropertyName("expired")]
    public bool Expired { get; set; }

    [JsonPropertyName("created_at")]
    public DateTime CreatedAt { get; set; }
}

public class WorkflowArtifactsResponse
{
    [JsonPropertyName("total_count")]
    public int TotalCount { get; set; }

    [JsonPropertyName("artifacts")]
    public List<WorkflowArtifact> Artifacts { get; set; } = new();
}
