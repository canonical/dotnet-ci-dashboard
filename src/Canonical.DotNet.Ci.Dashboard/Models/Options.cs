using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Models;

public record DashboardOptions
{
    /// <summary>The toolchain this deployment monitors (".NET", "Python"); used in titles and matrix labels.</summary>
    public string Toolchain { get; set; } = "";
    public List<PipelineOptions> Pipelines { get; set; } = [];
    public List<SnapOptions> Snaps { get; set; } = [];
    public ContentSnapsOptions? ContentSnaps { get; set; }
    public ArchiveOptions? Archive { get; set; }
    public int HistoryRuns { get; set; } = 20;
    /// <summary>Minutes between background loads of the overview data, under the 5-minute cache TTL; 0 disables.</summary>
    public int WarmupMinutes { get; set; } = 4;
    public SnapshotOptions Snapshots { get; set; } = new();
}

/// <summary>Where and how often <see cref="Services.SnapshotCollector"/> appends dashboard state; an empty Path disables it.</summary>
public record SnapshotOptions
{
    public string Path { get; set; } = "";
    public int IntervalMinutes { get; set; } = 30;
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
    /// <summary>Collapse captured versions to their first integer ("release/10.0.1xx" → "10"); off keeps "3.12" and "1.23" distinct.</summary>
    public bool MajorVersionOnly { get; set; }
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

/// <summary>Where the per-series release manifests live (one <c>{codename}.json</c> per series) and how to read Ubuntu versions.</summary>
public record ArchiveOptions
{
    /// <summary>"owner/repo", e.g. "canonical/dotnet-release-file-generator".</summary>
    public string ManifestsRepository { get; set; } = "";
    public string ManifestsPath { get; set; } = "";
    /// <summary>Regex with a named group <c>v</c> capturing the upstream version from the Ubuntu version.</summary>
    public string VersionRegex { get; set; } = "";
}

public class DashboardOptionsValidator : IValidateOptions<DashboardOptions>
{
    public ValidateOptionsResult Validate(string? name, DashboardOptions o)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(o.Toolchain)) errors.Add("Dashboard:Toolchain is required (for example \".NET\" or \"Python\").");
        if (o.Pipelines.Count == 0) errors.Add("Dashboard:Pipelines is empty.");
        foreach (var d in o.Pipelines.GroupBy(p => p.Slug).Where(g => g.Count() > 1))
            errors.Add($"Dashboard:Pipelines has duplicate Slug '{d.Key}'.");
        foreach (var d in o.Snaps.GroupBy(s => s.Name).Where(g => g.Count() > 1))
            errors.Add($"Dashboard:Snaps has duplicate Name '{d.Key}'.");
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
        if (o.Archive is { } a)
        {
            if (!Regex.IsMatch(a.ManifestsRepository, @"^[\w.-]+/[\w.-]+$") || string.IsNullOrWhiteSpace(a.ManifestsPath))
                errors.Add("Dashboard:Archive needs ManifestsRepository (owner/repo) and ManifestsPath.");
            try
            {
                if (!new Regex(a.VersionRegex).GetGroupNames().Contains("v"))
                    errors.Add("Dashboard:Archive:VersionRegex must have a named group 'v'.");
            }
            catch (ArgumentException e)
            {
                errors.Add($"Dashboard:Archive: invalid VersionRegex: {e.Message}");
            }
        }
        if (o.Snapshots.IntervalMinutes < 5) errors.Add("Dashboard:Snapshots:IntervalMinutes must be at least 5.");
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
