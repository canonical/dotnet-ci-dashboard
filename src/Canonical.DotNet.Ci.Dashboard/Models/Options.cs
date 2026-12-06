using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Models;

public record DashboardOptions
{
    public List<PipelineOptions> Pipelines { get; set; } = [];
    public List<SnapOptions> Snaps { get; set; } = [];
    public int HistoryRuns { get; set; } = 20;
}

public record PipelineOptions
{
    public string Slug { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Repository { get; set; } = "";
    public string Workflow { get; set; } = "";
    public string? MainVersion { get; set; }
    public List<StageOptions> Stages { get; set; } = [];
    public List<string> BlockedSteps { get; set; } = [];
}

public record StageOptions
{
    public string Name { get; set; } = "";
    /// <summary>Regex with named groups <c>version</c> and <c>release</c>.</summary>
    public string JobPattern { get; set; } = "";
    /// <summary>Artifact name template; placeholders <c>{v}</c>, <c>{codename}</c>, <c>{run}</c>.</summary>
    public string? Artifact { get; set; }
}

public record SnapOptions
{
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public string Repository { get; set; } = "";
    public string Upstream { get; set; } = "";
    public string UpstreamBranch { get; set; } = "";
}

public class DashboardOptionsValidator : IValidateOptions<DashboardOptions>
{
    public ValidateOptionsResult Validate(string? name, DashboardOptions o)
    {
        var errors = new List<string>();
        if (o.Pipelines.Count == 0) errors.Add("Dashboard:Pipelines is empty.");
        foreach (var p in o.Pipelines)
        {
            if (string.IsNullOrWhiteSpace(p.Slug) || string.IsNullOrWhiteSpace(p.Repository) || string.IsNullOrWhiteSpace(p.Workflow))
                errors.Add($"Pipeline '{p.Slug}' needs Slug, Repository and Workflow.");
            foreach (var s in p.Stages)
            {
                try
                {
                    var groups = new Regex(s.JobPattern).GetGroupNames();
                    if (!groups.Contains("version") || !groups.Contains("release"))
                        errors.Add($"Pipeline '{p.Slug}' stage '{s.Name}': JobPattern must have named groups 'version' and 'release'.");
                }
                catch (ArgumentException e)
                {
                    errors.Add($"Pipeline '{p.Slug}' stage '{s.Name}': invalid JobPattern regex: {e.Message}");
                }
            }
        }
        foreach (var s in o.Snaps)
            if (string.IsNullOrWhiteSpace(s.Name) || string.IsNullOrWhiteSpace(s.Repository) || string.IsNullOrWhiteSpace(s.Upstream))
                errors.Add($"Snap '{s.Name}' needs Name, Repository and Upstream.");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
