using System.Text.Json;
using Canonical.DotNet.Ci.Dashboard.Models;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>Snapshots as one JSON line each in <c>{Path}/{yyyy-MM}.jsonl</c> (UTC month of <see cref="Snapshot.At"/>).</summary>
// shortcut: JSONL scanned fully on read, move to SQLite past ~50k lines
public class SnapshotStore(IOptions<DashboardOptions> options, ILogger<SnapshotStore> log)
{
    // A line missing a field or with a null where none is allowed throws, so it is skipped as malformed.
    static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web) { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };

    readonly SemaphoreSlim gate = new(1);

    string Dir => options.Value.Snapshots.Path;

    public async Task AppendAsync(Snapshot s)
    {
        var line = JsonSerializer.Serialize(s, Json) + "\n";
        await gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Dir);
            // Closing the file flushes it.
            await File.AppendAllTextAsync(Path.Combine(Dir, $"{s.At.UtcDateTime:yyyy-MM}.jsonl"), line);
        }
        finally { gate.Release(); }
    }

    /// <summary>Snapshots at or after <paramref name="since"/>, oldest file first; malformed lines and unknown schema versions are skipped.</summary>
    public async Task<List<Snapshot>> ReadAsync(DateTimeOffset since)
    {
        var all = new List<Snapshot>();
        if (!Directory.Exists(Dir)) return all;
        var from = $"{since.UtcDateTime:yyyy-MM}.jsonl";
        foreach (var file in Directory.GetFiles(Dir, "????-??.jsonl").Where(f => string.CompareOrdinal(Path.GetFileName(f), from) >= 0).Order(StringComparer.Ordinal))
        {
            var n = 0;
            foreach (var line in await File.ReadAllLinesAsync(file))
            {
                n++;
                Snapshot? s = null;
                try { s = JsonSerializer.Deserialize<Snapshot>(line, Json); }
                catch (JsonException) { }
                if (s is null || s.SchemaVersion != Snapshot.CurrentSchema)
                    log.LogWarning("Skipping unreadable snapshot at {File}:{Line}", file, n);
                else if (s.At >= since)
                    all.Add(s);
            }
        }
        return all;
    }
}

public record Snapshot(int SchemaVersion, DateTimeOffset At, string Toolchain, PipelinePoint[] Pipelines, SnapPoint[] Snaps, ArchivePoint[] Archive)
{
    public const int CurrentSchema = 1;
}
public record PipelinePoint(string Slug, long RunId, string? Conclusion, double? DurationSeconds);
public record SnapPoint(string Snap, string Channel, string Version, int Revision, DateTimeOffset ReleasedAt);
public record ArchivePoint(string Source, string Series, string? Current, string? Proposed, int? LagDays, int? OpenBugs);
