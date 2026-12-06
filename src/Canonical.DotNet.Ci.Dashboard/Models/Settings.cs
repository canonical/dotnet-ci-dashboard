namespace Canonical.DotNet.Ci.Dashboard.Models;

public class GitHubSettings
{
    public string? Token { get; set; }
}

public class DashboardSettings
{
    public List<PipelineSettings> Pipelines { get; set; } = [];
    public List<SnapSettings> Snaps { get; set; } = [];
}

/// <summary>A GitHub Actions workflow shown as a .NET version × Ubuntu release matrix.</summary>
public class PipelineSettings
{
    public string Slug { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Repository { get; set; } = "";   // owner/name
    public string Workflow { get; set; } = "";     // workflow file name
    public List<StageSettings> Stages { get; set; } = [];
    // Failing on one of these steps means an upstream stage failed, not this one.
    public List<string> BlockedSteps { get; set; } = [];
    // .NET major version built from the VMR "main" branch.
    public string? MainVersion { get; set; }
}

public class StageSettings
{
    public string Name { get; set; } = "";
    public string JobPrefix { get; set; } = "";    // job name before " (matrix, values)"
    public string? Artifact { get; set; }          // template: {v} {codename} {run}
}

public class SnapSettings
{
    public string Name { get; set; } = "";         // Snap Store name
    public string Title { get; set; } = "";
    public string Repository { get; set; } = "";   // owner/name of the snap packaging repo
    public string Upstream { get; set; } = "";     // owner/name of the upstream project
    public string UpstreamBranch { get; set; } = "main";
}
