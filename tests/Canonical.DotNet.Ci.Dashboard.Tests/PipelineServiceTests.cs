using System.Text.Json;
using Canonical.DotNet.Ci.Dashboard.Models;
using Canonical.DotNet.Ci.Dashboard.Services;

namespace Canonical.DotNet.Ci.Dashboard.Tests;

// Job names, step names and artifact names below are copied from real canonical/toolchains-ci runs.
public class PipelineServiceTests
{
    private static readonly DashboardSettings Settings =
        JsonSerializer.Deserialize<JsonElement>(File.ReadAllText("appsettings.json"))
            .GetProperty("Dashboard").Deserialize<DashboardSettings>()!;

    private static PipelineSettings Packages => Settings.Pipelines.Single(p => p.Slug == "packages");
    private static PipelineSettings Vmr => Settings.Pipelines.Single(p => p.Slug == "vmr");

    private static readonly DateTime T0 = new(2026, 12, 4, 2, 0, 0, DateTimeKind.Utc);

    private static WorkflowJob Job(string name, string? conclusion = "success", int attempt = 1, int start = 0, int end = 10, string? failedStep = null) =>
        new(name.GetHashCode(), name, conclusion is null ? "in_progress" : "completed", conclusion, attempt,
            T0.AddMinutes(start), conclusion is null ? null : T0.AddMinutes(end), "https://github.com/job", null,
            failedStep is null ? [] : [new("Set up job", "completed", "success", 1), new(failedStep, "completed", "failure", 2)]);

    private static WorkflowRun Run(int attempt = 1) =>
        new(42, ".NET Packages Daily Build", "completed", "failure", "workflow_dispatch", "deb06a805229f1c0", "main",
            187, attempt, T0, T0.AddHours(5), T0, "https://github.com/run");

    [Theory]
    [InlineData("Prepare .NET source package (24.04:noble, release/10.0.1xx)", "Prepare", "10", "noble", "release/10.0.1xx")]
    [InlineData("Prepare .NET source package (26.04:resolute, v8.0.134)", "Prepare", "8", "resolute", "v8.0.134")]
    [InlineData("Build .NET source package (resolute, dotnet11)", "Build", "11", "resolute", null)]
    [InlineData("test-source-package (noble, dotnet9)", "Test", "9", "noble", null)]
    public void ParsesPackageJobNames(string name, string stage, string version, string series, string? sourceRef) =>
        Assert.Equal(new JobKey(stage, version, series, sourceRef), PipelineService.ParseJob(name, Packages));

    [Fact]
    public void ParsesVmrJobNames()
    {
        Assert.Equal(new JobKey("Build", "11", "noble", "main"),
            PipelineService.ParseJob("build (docker.io/library/ubuntu:24.04, main)", Vmr));
        Assert.Equal(new JobKey("Build", "9", "jammy", "release/9.0.1xx"),
            PipelineService.ParseJob("build (docker.io/library/ubuntu:22.04, release/9.0.1xx)", Vmr));
        Assert.Equal(new JobKey("Test", "8", "questing", null),
            PipelineService.ParseJob("test (docker.io/library/ubuntu:25.10, 8)", Vmr));
    }

    [Theory]
    [InlineData("check")]
    [InlineData("Build .NET source package")]
    [InlineData("Build .NET source package (resolute)")]
    public void IgnoresJobsOutsideTheMatrix(string name) => Assert.Null(PipelineService.ParseJob(name, Packages));

    [Fact]
    public void MissingUpstreamArtifactIsBlockedNotFailed()
    {
        var blocked = Job("test-source-package (noble, dotnet9)", "failure", failedStep: "Download source package artifact");
        var failed = Job("Build .NET source package (resolute, dotnet10)", "failure", failedStep: "Build source package");

        Assert.Equal((StageStatus.Blocked, "Download source package artifact"), PipelineService.GetStatus(blocked, Packages));
        Assert.Equal((StageStatus.Failure, "Build source package"), PipelineService.GetStatus(failed, Packages));
        Assert.Equal(StageStatus.Running, PipelineService.GetStatus(Job("x", null), Packages).Status);
    }

    [Fact]
    public void ArtifactIsMatchedByNameAndUploadTime()
    {
        var stage = Packages.Stages.Single(s => s.Name == "Build");
        var key = new JobKey("Build", "11", "noble", null);
        WorkflowArtifact Artifact(long id, string name, int minute) => new(id, name, 1000, false, T0.AddMinutes(minute));
        List<WorkflowArtifact> artifacts =
        [
            Artifact(1, "dotnet11-noble-deb-packages", 9),     // attempt 1
            Artifact(2, "dotnet11-noble-deb-packages", 69),    // attempt 2
            Artifact(3, "dotnet11-noble-source-package", 9),
            Artifact(4, "dotnet10-noble-deb-packages", 9),
        ];

        Assert.Equal(1, PipelineService.FindArtifact(stage, key, Job("b", start: 0, end: 10), 42, artifacts)?.Id);
        Assert.Equal(2, PipelineService.FindArtifact(stage, key, Job("b", start: 60, end: 70), 42, artifacts)?.Id);
        Assert.Null(PipelineService.FindArtifact(stage, key, Job("b", "failure", start: 20, end: 30), 42, artifacts));
        Assert.Null(PipelineService.FindArtifact(Packages.Stages.Single(s => s.Name == "Test"), key, Job("t"), 42, artifacts));
    }

    [Fact]
    public void VmrArtifactTemplateIncludesRunId()
    {
        var stage = Vmr.Stages.Single(s => s.Name == "Build");
        List<WorkflowArtifact> artifacts = [new(7, "dotnet10-jammy-42-artifacts", 5, false, T0.AddMinutes(5))];
        Assert.Equal(7, PipelineService.FindArtifact(stage, new("Build", "10", "jammy", null), Job("b"), 42, artifacts)?.Id);
    }

    [Fact]
    public void BuildsMatrixWithRealRetriesOnly()
    {
        List<WorkflowJob> jobs =
        [
            Job("Prepare .NET source package (24.04:noble, release/11.0.1xx)"),
            Job("Prepare .NET source package (24.04:noble, release/11.0.1xx)", attempt: 2),             // copied, not re-run
            Job("test-source-package (noble, dotnet11)", "failure", failedStep: "Run autopkgtest"),
            Job("test-source-package (noble, dotnet11)", attempt: 2, start: 60, end: 70),               // real retry
            Job("Prepare .NET source package (26.04:resolute, v8.0.134)", "failure", failedStep: "Derive build ID and source version"),
            Job("check"),
        ];

        var view = PipelineService.Build(Packages, Run(2), [Run(2)], jobs, []);

        Assert.Equal(["noble", "resolute"], view.Series);
        Assert.Equal(["11", "8"], view.Rows.Select(r => r.Version));
        Assert.Equal("release/11.0.1xx", view.Rows[0].SourceRef);

        var noble = view.Rows[0].Cells["noble"];
        Assert.Equal(["Prepare", "Test"], noble.Select(s => s.Stage));
        Assert.Empty(noble[0].PreviousAttempts);
        Assert.Equal(StageStatus.Success, noble[1].Status);
        Assert.Equal(StageStatus.Failure, Assert.Single(noble[1].PreviousAttempts).Status);

        Assert.Equal("Derive build ID and source version", view.Rows[1].Cells["resolute"][0].FailedStep);
        Assert.Equal("check", Assert.Single(view.UnmatchedJobs).Name);
        Assert.Equal(TimeSpan.FromMinutes(70), view.Duration);
    }
}

public class ParserTests
{
    [Fact]
    public void SnapStorePrefersAmd64LatestChannels()
    {
        const string json = """
            {"channel-map":[
              {"channel":{"architecture":"arm64","name":"stable","risk":"stable","track":"latest"},"version":"3.2.0-arm"},
              {"channel":{"architecture":"amd64","name":"stable","risk":"stable","track":"latest"},"version":"3.2.0-1092"},
              {"channel":{"architecture":"amd64","name":"2/edge","risk":"edge","track":"2"},"version":"other-track"},
              {"channel":{"architecture":"amd64","name":"edge","risk":"edge","track":"latest"},"version":"9744e1f"}
            ]}
            """;
        Assert.Equal(new SnapStoreInfo("3.2.0-1092", "9744e1f"), SnapStoreService.Parse(json));
    }

    [Fact]
    public void ParsesDistroInfoCsv()
    {
        string[] csv =
        [
            "version,codename,series,created,release,eol",
            "24.04 LTS,Noble Numbat,noble,2023-10-26,2024-04-25,2029-05-31",
            "25.10,Questing Quokka,questing,2025-04-17,2025-10-09,2026-07-09",
        ];
        Assert.Equal([("24.04", "noble"), ("25.10", "questing")], UbuntuReleases.Parse(csv));
    }
}
