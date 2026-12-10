using Canonical.DotNet.Ci.Dashboard.Models;
using Canonical.DotNet.Ci.Dashboard.Services;
using Microsoft.Extensions.Configuration;

namespace Canonical.DotNet.Ci.Dashboard.Tests;

public class MatrixBuilderTests
{
    // The real appsettings.json, so the configured regexes are what gets tested.
    internal static readonly DashboardOptions Options = new ConfigurationBuilder()
        .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json")).Build()
        .GetSection("Dashboard").Get<DashboardOptions>()!;

    static PipelineOptions Packages => Options.Pipelines.Single(p => p.Slug == "packages");
    static PipelineOptions Vmr => Options.Pipelines.Single(p => p.Slug == "vmr");
    static readonly UbuntuReleases Ubuntu = Fixture.Ubuntu;

    static PipelineRunView BuildPackages(long runId, IReadOnlyList<WorkflowArtifact>? artifacts = null)
    {
        var run = Fixture.Load<RunList>("packages-runs.json").WorkflowRuns.Single(r => r.Id == runId);
        var jobs = Fixture.Load<JobList>($"packages-jobs-{runId}.json").Jobs;
        return MatrixBuilder.Build(Packages, run, jobs, artifacts ?? [], Ubuntu, []);
    }

    [Theory]
    [InlineData("Prepare", "Prepare .NET source package (24.04:noble, release/10.0.1xx)", "10", "noble")]
    [InlineData("Prepare", "Prepare .NET source package (26.04:resolute, v8.0.134)", "8", "resolute")]
    [InlineData("Build", "Build .NET source package (noble, dotnet10)", "10", "noble")]
    [InlineData("Test", "test-source-package (resolute, dotnet11)", "11", "resolute")]
    public void Parses_packages_job_names(string stage, string job, string version, string release)
    {
        var s = Packages.Stages.Single(x => x.Name == stage);
        Assert.Equal((version, release), MatrixBuilder.ParseJob(s, job, Packages.MainVersion, Packages.MajorVersionOnly, Ubuntu));
    }

    [Theory]
    [InlineData("Build", "build (docker.io/library/ubuntu:22.04, main)", "11", "jammy")]
    [InlineData("Build", "build (docker.io/library/ubuntu:24.04, release/8.0.1xx)", "8", "noble")]
    [InlineData("Test", "test (docker.io/library/ubuntu:25.10, 10)", "10", "questing")]
    [InlineData("Test", "test (docker.io/library/ubuntu:99.04, 9)", "9", "99.04")]
    public void Parses_vmr_job_names(string stage, string job, string version, string release)
    {
        var s = Vmr.Stages.Single(x => x.Name == stage);
        Assert.Equal((version, release), MatrixBuilder.ParseJob(s, job, Vmr.MainVersion, Vmr.MajorVersionOnly, Ubuntu));
    }

    [Theory]
    [InlineData("3.12", "3.12")]       // Python
    [InlineData("1.23", "1.23")]       // Go
    [InlineData("1.85", "1.85")]       // Rust
    [InlineData("21", "21")]           // Java
    [InlineData("release/10.0.1xx", "release/10.0.1xx")]
    [InlineData("main", "4.0")]
    public void Versions_are_kept_as_captured_by_default(string raw, string expected)
    {
        Assert.Equal(expected, MatrixBuilder.NormaliseVersion(raw, "4.0", majorVersionOnly: false));
        var stage = new StageOptions { Name = "Test", JobPattern = @"^test \((?<release>[^,]+), (?<version>[^)]+)\)$" };
        Assert.Equal((expected, "noble"), MatrixBuilder.ParseJob(stage, $"test (24.04, {raw})", "4.0", false, Ubuntu));
    }

    [Theory]
    [InlineData("release/10.0.1xx", "10")]
    [InlineData("v8.0.134", "8")]
    [InlineData("dotnet10", "10")]
    [InlineData("main", "11")]
    [InlineData("nightly", "nightly")]
    public void Major_version_only_takes_the_first_integer(string raw, string expected) =>
        Assert.Equal(expected, MatrixBuilder.NormaliseVersion(raw, "11", majorVersionOnly: true));

    [Fact]
    public void Dotted_versions_stay_distinct_and_sort_numerically()
    {
        var p = new PipelineOptions { Slug = "py", Stages = [new() { Name = "Test", JobPattern = @"^test \((?<release>[^,]+), (?<version>[^)]+)\)$" }] };
        var run = Fixture.Load<RunList>("packages-runs.json").WorkflowRuns[0];
        WorkflowJob J(string v) => new(1, 1, $"test (24.04, {v})", "completed", "success", null, null, "u", null);

        var view = MatrixBuilder.Build(p, run, [J("3.9"), J("3.12"), J("3.11"), J("nightly"), J("dev")], [], Ubuntu, []);

        Assert.Equal(["3.12", "3.11", "3.9", "dev", "nightly"], view.Versions);
        Assert.Equal(5, view.Cells.Count);
        Assert.Equal(["11", "10", "9", "8"], MatrixBuilder.SortVersions(["8", "10", "9", "11"]));
        Assert.Equal(["1.23.1", "1.23", "1.9", "1"], MatrixBuilder.SortVersions(["1.9", "1", "1.23", "1.23.1"]));
    }

    [Fact]
    public void Unrelated_job_names_do_not_parse()
    {
        Assert.Null(MatrixBuilder.ParseJob(Packages.Stages[0], "Summarise results", null, true, Ubuntu));
    }

    [Fact]
    public void Missing_distro_info_keeps_numeric_release()
    {
        var none = new UbuntuReleases("/nonexistent/ubuntu.csv");
        Assert.False(none.Available);
        Assert.Equal("22.04", none.ToCodename("docker.io/library/ubuntu:22.04"));
        Assert.Equal("noble", none.ToCodename("24.04:noble"));
    }

    [Fact]
    public void Packages_fixture_gives_4_versions_by_2_releases_by_3_stages()
    {
        var view = BuildPackages(47249919690);

        Assert.Equal(["11", "10", "9", "8"], view.Versions);
        Assert.Equal(["resolute", "noble"], view.Releases);
        Assert.Equal(8, view.Cells.Count);
        Assert.All(view.Cells.Values, c => Assert.Equal(["Prepare", "Build", "Test"], c.Stages.Select(s => s.Stage)));

        string Outcome(string v, string r, string stage) =>
            view.Cells[(v, r)].Stages.Single(s => s.Stage == stage) is var s ? MatrixBuilder.Outcome(s.Status, s.Conclusion, s.Blocked) : "";

        Assert.All(new[] { "Prepare", "Build", "Test" }, st => Assert.Equal("success", Outcome("11", "noble", st)));
        Assert.Equal("success", Outcome("10", "resolute", "Prepare"));
        Assert.Equal("failure", Outcome("10", "resolute", "Build")); // failed at "Build source package"
        Assert.Equal("blocked", Outcome("10", "resolute", "Test"));  // failed at "Download binary packages artifact"
        Assert.Equal("failure", Outcome("9", "noble", "Prepare"));
        Assert.Equal("blocked", Outcome("9", "noble", "Build"));     // failed at "Download source package artifact"
        Assert.Equal("failure", MatrixBuilder.CellOutcome(view.Cells[("9", "noble")]));
        Assert.Equal("success", MatrixBuilder.CellOutcome(view.Cells[("10", "noble")]));
    }

    [Fact]
    public void Artifacts_match_by_template_with_fixture_sizes()
    {
        var view = BuildPackages(47249919690, Fixture.Load<ArtifactList>("packages-artifacts.json").Artifacts);
        var cell = view.Cells[("10", "noble")];

        var source = Assert.Single(cell.Stages.Single(s => s.Stage == "Prepare").Artifacts);
        Assert.Equal(("dotnet10-noble-source-package", 232870091L), (source.Name, source.SizeInBytes));
        var debs = Assert.Single(cell.Stages.Single(s => s.Stage == "Build").Artifacts);
        Assert.Equal(("dotnet10-noble-deb-packages", 1429434976L), (debs.Name, debs.SizeInBytes));
        Assert.Empty(cell.Stages.Single(s => s.Stage == "Test").Artifacts);
        Assert.Empty(view.Cells[("9", "noble")].Stages.Single(s => s.Stage == "Prepare").Artifacts);
    }

    [Fact]
    public void Duplicate_artifacts_pick_newest_created_before_job_end_and_keep_expired()
    {
        var done = DateTimeOffset.Parse("2026-12-04T05:00:00Z");
        var job = new WorkflowJob(1, 2, "x", "completed", "success", done.AddHours(-1), done, "u", null);
        WorkflowArtifact A(long id, string at, bool expired = false) => new(id, "dotnet10-noble-deb-packages", 10, DateTimeOffset.Parse(at), expired);
        var artifacts = new[] { A(1, "2026-12-04T03:00:00Z"), A(2, "2026-12-04T04:30:00Z", expired: true), A(3, "2026-12-04T06:00:00Z") };

        var hit = MatrixBuilder.MatchArtifact("dotnet{v}-{codename}-deb-packages", ("10", "noble"), 1, job, artifacts);

        Assert.Equal(2, hit!.Id);
        Assert.True(hit.Expired);
        Assert.Equal("dotnet10-noble-42-artifacts",
            MatrixBuilder.MatchArtifact("dotnet{v}-{codename}-{run}-artifacts", ("10", "noble"), 42, job,
                [new(9, "dotnet10-noble-42-artifacts", 1, done, false)])!.Name);
    }

    [Fact]
    public void Multi_attempt_run_keeps_current_and_real_retries_only()
    {
        var view = BuildPackages(46793412136); // run_attempt 2, filter=all → 48 jobs

        var test = view.Cells[("11", "resolute")].Stages.Single(s => s.Stage == "Test");
        Assert.Equal((2, "success"), (test.Job.RunAttempt, test.Conclusion));
        var previous = Assert.Single(test.PreviousAttempts);
        Assert.Equal((1, "failure"), (previous.RunAttempt, previous.Conclusion));

        // Jobs that were not re-run are repeated by filter=all; they are not retries.
        Assert.Equal(1, view.Cells.Values.SelectMany(c => c.Stages).Count(s => s.PreviousAttempts.Count > 0));
        Assert.All(view.Cells.Values.SelectMany(c => c.Stages), s => Assert.Equal(2, s.Job.RunAttempt));
    }

    [Fact]
    public void Unmatched_jobs_are_ignored()
    {
        var run = Fixture.Load<RunList>("packages-runs.json").WorkflowRuns[0];
        var jobs = Fixture.Load<JobList>("packages-jobs-47249919690.json").Jobs
            .Append(new WorkflowJob(9, 1, "Notify Mattermost", "completed", "failure", null, null, "u", null)).ToList();

        Assert.Equal(8, MatrixBuilder.Build(Packages, run, jobs, [], Ubuntu, []).Cells.Count);
    }

    [Fact]
    public void Vmr_fixture_maps_main_and_docker_releases()
    {
        var run = Fixture.Load<RunList>("vmr-runs.json").WorkflowRuns[0];
        var view = MatrixBuilder.Build(Vmr, run, Fixture.Load<JobList>("vmr-jobs.json").Jobs, [], Ubuntu, []);

        Assert.Equal(["11", "10", "9", "8"], view.Versions);
        Assert.Equal(["resolute", "questing", "noble", "jammy"], view.Releases);
        Assert.Equal("success", view.Cells[("11", "jammy")].Stages.Single(s => s.Stage == "Build").Conclusion);
        Assert.Equal(16, view.Cells.Count);
    }

    [Fact]
    public void History_summarises_three_runs_newest_first()
    {
        var runs = Fixture.Load<RunList>("packages-runs.json").WorkflowRuns;
        var input = runs.Select(r => (r, (IReadOnlyList<WorkflowJob>)LatestAttempt(Fixture.Load<JobList>($"packages-jobs-{r.Id}.json").Jobs))).ToList();

        var h = MatrixBuilder.Summarise(Packages, input, Ubuntu);

        Assert.Equal([47249919690L, 47018304370L, 46793412136L], h.Runs.Select(r => r.Id));
        Assert.Equal(8, h.Keys.Count);
        Assert.Equal(("11", "resolute"), h.Keys[0]);
        Assert.Equal(["success", "success", "success"], h.Outcome[("11", "noble")]);
        Assert.Equal("failure", h.Outcome[("10", "resolute")][0]);
        Assert.Equal("success", h.Outcome[("11", "resolute")][2]); // attempt 2 fixed it

        // Cell duration = sum of its stage jobs.
        var cell = MatrixBuilder.Build(Packages, runs[0], input[0].Item2, [], Ubuntu, []).Cells[("11", "noble")];
        var expected = cell.Stages.Aggregate(TimeSpan.Zero, (t, s) => t + (s.Job.CompletedAt!.Value - s.Job.StartedAt!.Value));
        Assert.Equal(expected, h.Duration[("11", "noble")][0]);
        Assert.True(expected > TimeSpan.FromMinutes(30));
    }

    [Fact]
    public void History_keeps_cells_missing_from_some_runs_as_null()
    {
        var runs = Fixture.Load<RunList>("packages-runs.json").WorkflowRuns;
        var oldest = Fixture.Load<JobList>("packages-jobs-46793412136.json").Jobs
            .Where(j => !j.Name.Contains("dotnet11") && !j.Name.Contains("11.0.1xx")).ToList(); // .NET 11 added later
        var input = new List<(WorkflowRun, IReadOnlyList<WorkflowJob>)>
        {
            (runs[0], Fixture.Load<JobList>("packages-jobs-47249919690.json").Jobs),
            (runs[2], LatestAttempt(oldest)),
        };

        var h = MatrixBuilder.Summarise(Packages, input, Ubuntu);

        Assert.Equal(["success", null], h.Outcome[("11", "noble")]);
        Assert.Null(h.Duration[("11", "noble")][1]);
        Assert.NotNull(h.Outcome[("10", "noble")][1]);
    }

    [Fact]
    public void Cell_outcome_takes_the_worst_stage()
    {
        StageResult S(string? conclusion, bool blocked = false, string status = "completed") =>
            new("s", status, conclusion, blocked, new WorkflowJob(1, 1, "j", status, conclusion, null, null, "u", null), [], []);
        string? Worst(params StageResult[] s) => MatrixBuilder.CellOutcome(new MatrixCell("10", "noble", s));

        Assert.Equal("failure", Worst(S("success"), S("failure", blocked: false), S("failure", blocked: true)));
        Assert.Equal("blocked", Worst(S("success"), S("cancelled"), S("failure", blocked: true)));
        Assert.Equal("cancelled", Worst(S("success"), S(null, status: "in_progress"), S("cancelled")));
        Assert.Equal("in_progress", Worst(S("success"), S(null, status: "queued")));
        Assert.Equal("success", Worst(S("success"), S("skipped")));
        Assert.Null(Worst());
    }

    // What filter=latest returns: only the highest attempt of each job.
    static List<WorkflowJob> LatestAttempt(IEnumerable<WorkflowJob> jobs) =>
        jobs.GroupBy(j => j.Name).Select(g => g.MaxBy(j => j.RunAttempt)!).ToList();
}
