using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Models;

public record DashboardOptions
{
    public List<PipelineOptions> Pipelines { get; set; } = [];
    public List<SnapOptions> Snaps { get; set; } = [];
    public ContentSnapsOptions? ContentSnaps { get; set; }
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
    /// <summary>Upstream owner/repo; empty when the snap has no upstream project.</summary>
    public string Upstream { get; set; } = "";
    public string UpstreamBranch { get; set; } = "";
    /// <summary>Workflow file names that count for the Build signal; empty = every workflow in the repo.</summary>
    public List<string> Workflows { get; set; } = [];
    public bool TrackPrereleases { get; set; }
    /// <summary>Release streams of one product across tracks and snaps (PowerShell stable, LTS, preview); empty for plain snaps.</summary>
    public List<SnapStream> Streams { get; set; } = [];
}

/// <summary>One upstream release line published to <c>{Snap}</c> on <c>{Track}/edge</c>, then promoted to <c>{Track}/stable</c>.</summary>
public record SnapStream
{
    public string Title { get; set; } = "";
    public string Snap { get; set; } = "";
    public string Track { get; set; } = "latest";
    public string Workflow { get; set; } = "";
    /// <summary>Microsoft buildinfo JSON with the upstream <c>ReleaseTag</c> for this stream.</summary>
    public string BuildInfo { get; set; } = "";
}

public record ContentSnapsOptions
{
    public string Repository { get; set; } = "";
    /// <summary>Display text per snap prefix; which versions exist comes from the repo's <c>snaps/</c> directory.</summary>
    public List<ContentKind> Kinds { get; set; } = [];

    /// <summary>"dotnet-sdk" + "8.0" = "dotnet-sdk-80".</summary>
    public static string SnapName(ContentKind k, ContentVersion v) => $"{k.Prefix}-{v.Version.Replace(".", "")}";
}

public record ContentKind
{
    public string Prefix { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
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
        {
            if (string.IsNullOrWhiteSpace(s.Name) || string.IsNullOrWhiteSpace(s.Repository))
                errors.Add($"Snap '{s.Name}' needs Name and Repository.");
            if (s.Name == "content")
                errors.Add("Snap name 'content' is reserved for the /snaps/content page.");
            if (!string.IsNullOrWhiteSpace(s.UpstreamBranch) && string.IsNullOrWhiteSpace(s.Upstream))
                errors.Add($"Snap '{s.Name}' has UpstreamBranch but no Upstream.");
            foreach (var st in s.Streams)
                if (string.IsNullOrWhiteSpace(st.Snap) || string.IsNullOrWhiteSpace(st.Track) || string.IsNullOrWhiteSpace(st.Workflow)
                    || !Uri.TryCreate(st.BuildInfo, UriKind.Absolute, out var u) || u.Scheme != "https")
                    errors.Add($"Snap '{s.Name}' stream '{st.Title}' needs Snap, Track, Workflow and an https BuildInfo URL.");
        }
        if (o.ContentSnaps is { } c)
        {
            if (string.IsNullOrWhiteSpace(c.Repository) || c.Kinds.Count == 0)
                errors.Add("Dashboard:ContentSnaps needs Repository and Kinds.");
        }
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
