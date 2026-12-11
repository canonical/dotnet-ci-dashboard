using Canonical.DotNet.Ci.Dashboard.Models;

namespace Canonical.DotNet.Ci.Dashboard.Services;

public static class Format
{
    public static string Duration(TimeSpan? d) => d switch
    {
        null => "—",
        { TotalMinutes: < 1 } t => $"{Math.Max(0, (int)t.TotalSeconds)}s",
        { TotalHours: < 1 } t => $"{t.Minutes}m {t.Seconds:00}s",
        var t => $"{(int)t.Value.TotalHours}h {t.Value.Minutes:00}m",
    };

    public static string ShortSha(string? s) => s is { Length: > 7 } ? s[..7] : s ?? "";

    /// <summary>Wall time of a run: until its last update once completed, else until <paramref name="now"/>.</summary>
    public static TimeSpan? RunDuration(WorkflowRun r, DateTimeOffset now) => (r.Status == "completed" ? r.UpdatedAt : now) - r.RunStartedAt;

    public static string Ago(DateTimeOffset? when, DateTimeOffset? now = null)
    {
        if (when is null) return "—";
        var d = (now ?? DateTimeOffset.UtcNow) - when.Value;
        static string N(int n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")} ago";
        return d.TotalMinutes < 1 ? "just now"
            : d.TotalHours < 1 ? N((int)d.TotalMinutes, "minute")
            : d.TotalDays < 1 ? N((int)d.TotalHours, "hour")
            : N((int)d.TotalDays, "day");
    }

    public static string Bytes(long b)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = b;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{b} B" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{v:0.0} {units[i]}");
    }

    public static string Date(DateTimeOffset? d) => d?.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'") ?? "—";
}
