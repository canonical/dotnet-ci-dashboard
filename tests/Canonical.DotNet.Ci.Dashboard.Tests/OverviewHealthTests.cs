using Canonical.DotNet.Ci.Dashboard.Models;
using Canonical.DotNet.Ci.Dashboard.Services;

namespace Canonical.DotNet.Ci.Dashboard.Tests;

public class OverviewHealthTests
{
    static readonly PipelineOptions Matrix = new() { Slug = "m", Stages = [new() { Name = "Build", JobPattern = "x" }] };
    static readonly PipelineOptions RunOnly = new() { Slug = "r" };

    static WorkflowRun Run(string status, string? conclusion) =>
        new(1, 1, 1, status, conclusion, "schedule", "abc1234", "main", "u", ".github/workflows/w.yml",
            DateTimeOffset.UnixEpoch, null, DateTimeOffset.UnixEpoch);

    static PipelineRunView View(WorkflowRun run, params (string Status, string? Conclusion, bool Blocked)[] cells) =>
        new(run, [], [], cells.Select((c, i) => new MatrixCell($"{i}", "noble",
                [new("Build", c.Status, c.Conclusion, c.Blocked, new WorkflowJob(i, 1, "j", c.Status, c.Conclusion, null, null, "u", null), [], [])]))
            .ToDictionary(c => (c.Version, c.Release)), []);

    [Theory]
    [InlineData("completed", "success", Signal.Ok)]
    [InlineData("completed", "failure", Signal.Fail)]
    [InlineData("completed", "cancelled", Signal.Warn)]
    [InlineData("completed", "skipped", Signal.Info)]
    [InlineData("in_progress", null, Signal.Info)]
    [InlineData("queued", null, Signal.Info)]
    public void Run_only_pipeline_follows_the_run(string status, string? conclusion, Signal expected) =>
        Assert.Equal(expected, OverviewHealth.Pipeline(RunOnly, View(Run(status, conclusion)), null));

    [Fact]
    public void Matrix_cells_count_even_when_the_run_passed()
    {
        var ok = Run("completed", "success");
        Assert.Equal(Signal.Ok, OverviewHealth.Pipeline(Matrix, View(ok, ("completed", "success", false), ("completed", "success", false)), null));
        Assert.Equal(Signal.Info, OverviewHealth.Pipeline(Matrix, View(ok, ("completed", "success", false), ("completed", "skipped", false)), null));
        Assert.Equal(Signal.Info, OverviewHealth.Pipeline(Matrix, View(ok, ("completed", "skipped", false)), null)); // nothing actually checked
        Assert.Equal(Signal.Fail, OverviewHealth.Pipeline(Matrix, View(ok, ("completed", "success", false), ("completed", "failure", false)), null));
        Assert.Equal(Signal.Warn, OverviewHealth.Pipeline(Matrix, View(ok, ("completed", "failure", true)), null)); // blocked
        Assert.Equal(Signal.Warn, OverviewHealth.Pipeline(Matrix, View(ok, ("completed", "cancelled", false)), null));
        Assert.Equal(Signal.Info, OverviewHealth.Pipeline(Matrix, View(Run("in_progress", null), ("completed", "success", false), ("in_progress", null, false)), null));
        Assert.Equal(Signal.Fail, OverviewHealth.Pipeline(Matrix, View(Run("in_progress", null), ("completed", "failure", false)), null));
    }

    [Fact]
    public void Missing_runs_cells_or_sources_are_warn_not_fail()
    {
        Assert.Equal(Signal.Warn, OverviewHealth.Pipeline(Matrix, null, "GitHub returned 500"));
        Assert.Equal(Signal.Warn, OverviewHealth.Pipeline(RunOnly, null, null)); // no runs
        Assert.Equal(Signal.Warn, OverviewHealth.Pipeline(Matrix, View(Run("completed", "success")), null)); // no matching cells
        Assert.Equal(Signal.Fail, OverviewHealth.Pipeline(Matrix, View(Run("completed", "failure")), null));
        Assert.Equal(Signal.Info, OverviewHealth.Pipeline(Matrix, View(Run("queued", null)), null)); // no jobs yet
        Assert.Equal(Signal.Ok, OverviewHealth.Pipeline(RunOnly, View(Run("completed", "success")), null)); // run-only has no cells
    }

    [Fact]
    public void Aggregate_is_worst_and_never_green_while_loading_or_empty()
    {
        Assert.Equal(Signal.Ok, OverviewHealth.Aggregate([Signal.Ok, Signal.Ok], loading: false));
        Assert.Equal(Signal.Fail, OverviewHealth.Aggregate([Signal.Ok, Signal.Fail, Signal.Warn], loading: false));
        Assert.Equal(Signal.Info, OverviewHealth.Aggregate([Signal.Ok], loading: true));
        Assert.Equal(Signal.Info, OverviewHealth.Aggregate([], loading: true));
        Assert.Equal(Signal.Warn, OverviewHealth.Aggregate([Signal.Ok, Signal.Warn], loading: true));
        Assert.Equal(Signal.Info, OverviewHealth.Aggregate([], loading: false)); // nothing configured
    }
}
