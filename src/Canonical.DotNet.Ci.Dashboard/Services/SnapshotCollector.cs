using Canonical.DotNet.Ci.Dashboard.Models;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>Appends a <see cref="Snapshot"/> every <c>Dashboard:Snapshots:IntervalMinutes</c>; off when <c>Dashboard:Snapshots:Path</c> is empty.</summary>
public class SnapshotCollector(IServiceScopeFactory scopes, SnapshotStore store, IOptions<DashboardOptions> options, ILogger<SnapshotCollector> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var o = options.Value.Snapshots;
        if (string.IsNullOrWhiteSpace(o.Path)) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(o.IntervalMinutes));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                await store.AppendAsync(await CollectAsync(scope.ServiceProvider, log));
            }
            // Disk full, permissions: keep serving, try again next interval.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.LogError(e, "Writing a snapshot to {Path} failed", o.Path);
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>The current state through the same cached services the pages use; a failing source leaves only its section empty.</summary>
    public static async Task<Snapshot> CollectAsync(IServiceProvider sp, ILogger log)
    {
        var pipelines = sp.GetRequiredService<PipelineService>();
        var snaps = sp.GetRequiredService<SnapService>();
        var launchpad = sp.GetRequiredService<LaunchpadService>();
        var now = DateTimeOffset.UtcNow;

        var p = Section("pipelines", log, async () => (await Task.WhenAll(pipelines.Pipelines.Select(async x => (x.Slug, Stageless: x.Stages.Count == 0, View: await pipelines.GetRunAsync(x)))))
            .Where(x => x.View is not null)
            .Select(x => new PipelinePoint(x.Slug, x.View!.Run.Id, x.View.Run.Conclusion, Duration(x.View, x.Stageless)?.TotalSeconds)));
        var s = Section("snaps", log, async () => (await Task.WhenAll(snaps.Snaps.SelectMany(x => x.Streams.Select(st => st.Snap).Prepend(x.Name)).Distinct()
                .Select(async n => (Name: n, Store: await snaps.GetStoreAsync(n)))))
            .SelectMany(x => x.Store?.Channels.Select(c => new SnapPoint(x.Name, c.Name, c.Version, c.Revision, c.CreatedAt)) ?? []));
        var a = Section("archive", log, async () =>
        {
            if (!launchpad.Enabled) return [];
            var m = await launchpad.GetManifestsAsync();
            var views = await Task.WhenAll(m.Packages.Where(x => !x.Eol).Select(x => launchpad.GetViewAsync(x, m.Series)));
            return views.SelectMany(v => v.Series.Select(x => new ArchivePoint(v.Package.Source, x.Series, x.Current?.Version, x.Proposed?.Version, x.LagDays, v.OpenBugs)));
        });
        return new(Snapshot.CurrentSchema, now, sp.GetRequiredService<IOptions<DashboardOptions>>().Value.Toolchain, await p, await s, await a);
    }

    /// <summary>
    /// Wall time of a completed run's current attempt: first matrix job start to last job end. updated_at moves on
    /// late events (re-runs, log/artifact expiry), so it is not used when jobs are known. Null while running or when no current-attempt job has finished.
    /// </summary>
    static TimeSpan? Duration(PipelineRunView v, bool stageless)
    {
        if (v.Run.Status != "completed") return null;
        var jobs = v.Cells.Values.SelectMany(c => c.Stages).Select(s => s.Job)
            .Where(j => j.RunAttempt == v.Run.RunAttempt && j is { StartedAt: not null, CompletedAt: not null }).ToList();
        // shortcut: run-only pipelines fetch no jobs, so they fall back to updated_at - run_started_at, which a late update inflates; fetch their jobs if those durations matter.
        return stageless ? v.Run.UpdatedAt - v.Run.RunStartedAt
            : jobs.Count > 0 ? jobs.Max(j => j.CompletedAt) - jobs.Min(j => j.StartedAt) : null;
    }

    static async Task<T[]> Section<T>(string name, ILogger log, Func<Task<IEnumerable<T>>> load)
    {
        try { return [.. await load()]; }
        catch (Exception e) when (GitHubClient.IsSourceError(e))
        {
            log.LogWarning("Snapshot section {Name} left empty: {Message}", name, e.Message);
            return [];
        }
    }
}
