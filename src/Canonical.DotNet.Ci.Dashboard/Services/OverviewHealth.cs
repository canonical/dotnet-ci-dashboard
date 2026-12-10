using Canonical.DotNet.Ci.Dashboard.Models;

namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>Traffic lights for the overview. A source we could not read is Warn, never Fail: an outage is not a broken build.</summary>
public static class OverviewHealth
{
    /// <summary>Worst of the latest run and its matrix cells; no run, or a finished matrix run with no matched cells, is Warn.</summary>
    public static Signal Pipeline(PipelineOptions pipeline, PipelineRunView? view, string? error)
    {
        if (error is not null || view is null) return Signal.Warn;
        var levels = view.Cells.Values.Select(MatrixBuilder.CellOutcome)
            .Append(MatrixBuilder.Outcome(view.Run.Status, view.Run.Conclusion, false))
            .Select(Level).ToList();
        // A queued run has no jobs yet; only a finished one proves the JobPatterns match nothing.
        if (pipeline.Stages.Count > 0 && view.Cells.Count == 0 && view.Run.Status == "completed") levels.Add(Signal.Warn);
        return levels.Max();
    }

    /// <summary>Worst loaded signal; while loading at least Info so a partial view is never green; nothing configured is Info.</summary>
    public static Signal Aggregate(IEnumerable<Signal> levels, bool loading)
    {
        var worst = levels.DefaultIfEmpty(Signal.Info).Max();
        return loading && worst < Signal.Info ? Signal.Info : worst;
    }

    static Signal Level(string? outcome) => outcome switch
    {
        "success" => Signal.Ok,
        "failure" => Signal.Fail,
        "blocked" or "cancelled" => Signal.Warn,
        _ => Signal.Info, // in_progress, skipped
    };
}
