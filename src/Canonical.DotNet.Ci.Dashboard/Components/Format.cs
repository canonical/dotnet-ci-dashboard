using Canonical.DotNet.Ci.Dashboard.Services;

namespace Canonical.DotNet.Ci.Dashboard.Components;

/// <summary>Display helpers shared by the pages.</summary>
public static class Format
{
    public static string Duration(TimeSpan? d) => d switch
    {
        null => "",
        { TotalHours: >= 1 } t => $"{(int)t.TotalHours}h {t.Minutes}m",
        { TotalMinutes: >= 1 } t => $"{t.Minutes}m {t.Seconds}s",
        { } t => $"{t.Seconds}s",
    };

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0.0} KB",
        _ => $"{bytes} B",
    };

    public static string Date(DateTime? utc) => utc?.ToString("yyyy-MM-dd HH:mm 'UTC'") ?? "";

    public static string Ago(DateTime utc) => (DateTime.UtcNow - utc) switch
    {
        { TotalMinutes: < 1 } => "just now",
        { TotalHours: < 1 } t => $"{(int)t.TotalMinutes} min ago",
        { TotalDays: < 1 } t => $"{(int)t.TotalHours} h ago",
        { } t => $"{(int)t.TotalDays} d ago",
    };

    /// <summary>Status of a GitHub run or job from its raw status/conclusion fields.</summary>
    public static StageStatus Status(string status, string? conclusion) =>
        PipelineService.GetStatus(new(0, "", status, conclusion, 0, null, null, "", null, null), new()).Status;

    public static string LabelClass(StageStatus s) => s switch
    {
        StageStatus.Success => "p-status-label--positive",
        StageStatus.Failure => "p-status-label--negative",
        StageStatus.Blocked or StageStatus.Cancelled => "p-status-label--caution",
        StageStatus.Running or StageStatus.Queued => "p-status-label--information",
        _ => "p-status-label",
    };

    public static string FirstLine(string message) => message.Split('\n')[0];
}
