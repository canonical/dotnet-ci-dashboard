using System.Diagnostics;
using Canonical.DotNet.Ci.Dashboard.Models;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>Reloads the overview data every <c>Dashboard:WarmupMinutes</c> so visitors never hit a cold cache.</summary>
public class WarmupService(IServiceScopeFactory scopes, IOptions<DashboardOptions> options, IConfiguration config, ILogger<WarmupService> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var interval = TimeSpan.FromMinutes(options.Value.WarmupMinutes);
        if (interval <= TimeSpan.Zero) return;
        // Without a token the 60 requests/hour would go to the warmup instead of visitors.
        if (string.IsNullOrEmpty(config["GitHub:Token"]))
        {
            log.LogInformation("Warmup disabled: GitHub__Token is not set");
            return;
        }
        using var timer = new PeriodicTimer(interval);
        do
        {
            // Refetch every short-lived entry; ones fetched during this cycle expire later and are reused.
            CacheExtensions.RefreshBefore.Value = DateTimeOffset.UtcNow + GitHubClient.Short;
            using var scope = scopes.CreateScope();
            var pipelines = scope.ServiceProvider.GetRequiredService<PipelineService>();
            var snaps = scope.ServiceProvider.GetRequiredService<SnapService>();
            var sw = Stopwatch.StartNew();
            var loads = pipelines.Pipelines.Select(p => Load(p.Slug, () => pipelines.GetRunAsync(p)))
                .Concat(snaps.Snaps.Select(s => Load(s.Name, () => snaps.GetHealthAsync(s, includeIssues: false))));
            var ok = (await Task.WhenAll(loads)).Count(x => x);
            log.LogInformation("Warmup cycle: {Ok} of {Total} sources loaded in {Ms} ms", ok, pipelines.Pipelines.Count + snaps.Snaps.Count, sw.ElapsedMilliseconds);
        } while (await timer.WaitForNextTickAsync(ct));
    }

    async Task<bool> Load(string name, Func<Task> load)
    {
        try { await load(); return true; }
        catch (Exception e) when (GitHubClient.IsSourceError(e))
        {
            log.LogWarning("Warmup of {Name} failed: {Message}", name, e.Message);
            return false;
        }
    }
}
