using System.Text.Json;
using Canonical.DotNet.Ci.Dashboard.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>
/// The release-file-generator manifests (which source package is in which archive per series) and anonymous
/// Launchpad reads of those archives: published sources and open bug counts.
/// </summary>
public class LaunchpadService(IHttpClientFactory httpFactory, IMemoryCache cache, GitHubClient gh, SnapService snaps, UbuntuReleases ubuntu, IOptions<DashboardOptions> options,
    TimeProvider? clock = null)
{
    public const string Api = "https://api.launchpad.net/devel/";
    public static readonly TimeSpan Ttl = TimeSpan.FromHours(1);
    const int MaxPages = 20;
    const string RawGitHub = "https://raw.githubusercontent.com/";

    // Launchpad is slow: keep at most 4 requests in flight across all pages.
    static readonly SemaphoreSlim Gate = new(4);

    /// <summary>The manifests' <c>archive</c> values and their Launchpad archive paths.</summary>
    public static readonly Dictionary<string, string> ArchivePaths = new()
    {
        ["ubuntu"] = "ubuntu/+archive/primary",
        ["backports"] = "~dotnet/+archive/ubuntu/backports",
        ["previews"] = "~dotnet/+archive/ubuntu/previews",
    };

    public bool Enabled => options.Value.Archive is not null;

    DateOnly Today => DateOnly.FromDateTime((clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);

    /// <summary>The package's page in a known <paramref name="archive"/>.</summary>
    public static string WebUrl(string archive, string source) => archive == "ubuntu"
        ? $"https://launchpad.net/ubuntu/+source/{source}"
        : $"https://launchpad.net/{ArchivePaths[archive]}/+packages?field.name_filter={source}";

    /// <summary>
    /// Every <c>{codename}.json</c> manifest for a supported series (all of them without distro-info), pivoted per source package.
    /// Series newest first, packages by channel newest first.
    /// </summary>
    public Task<UbuntuManifests> GetManifestsAsync() =>
        cache.GetOrFetchAsync("lp:manifests", GitHubClient.Short, async () =>
        {
            var a = options.Value.Archive!;
            var supported = ubuntu.Available ? ubuntu.Supported(Today) : null;
            var files = (await gh.GetAsync<List<RepoContent>>($"repos/{a.ManifestsRepository}/contents/{a.ManifestsPath}", GitHubClient.Short))
                .Where(f => f.Type == "file" && f.Name.EndsWith(".json", StringComparison.Ordinal))
                .Select(f => (Series: f.Name[..^".json".Length], f.DownloadUrl))
                .Where(f => supported?.Contains(f.Series) ?? true);
            var manifests = await Task.WhenAll(files.Select(async f =>
            {
                if (f.DownloadUrl?.StartsWith(RawGitHub, StringComparison.Ordinal) != true)
                    throw new HttpRequestException($"Manifest {f.Series}.json has a download URL outside {RawGitHub}.");
                using var r = await httpFactory.CreateClient("public").GetAsync(f.DownloadUrl);
                if (!r.IsSuccessStatusCode)
                    throw new HttpRequestException($"Manifest {f.Series}.json returned {(int)r.StatusCode}.");
                var entries = await r.Content.ReadFromJsonAsync<List<ReleaseManifestEntry?>>(SnapService.StoreJson);
                // Untrusted schema: a null list, null entry or missing required field is a source error, not a crash.
                if (entries is null || entries.Any(e => e is null || string.IsNullOrEmpty(e.ChannelVersion) || string.IsNullOrEmpty(e.SupportPhase)
                        || string.IsNullOrEmpty(e.SourcePackageName) || string.IsNullOrEmpty(e.Archive)))
                    throw new JsonException($"Manifest {f.Series}.json has an entry without channel-version, support-phase, source-package-name or archive.");
                return (f.Series, Entries: entries.Select(e => e!).ToList());
            }));
            var packages = manifests.SelectMany(m => m.Entries.Select(e => (m.Series, Entry: e)))
                .GroupBy(x => x.Entry.SourcePackageName)
                .Select(g => new UbuntuPackage(g.Key, g.First().Entry.ChannelVersion, g.All(x => x.Entry.SupportPhase == "eol"), g.First().Entry.EolDate,
                    g.DistinctBy(x => x.Series).ToDictionary(x => x.Series, x => x.Entry.Archive)))
                .OrderByDescending(p => Version.TryParse(p.Channel, out var v) ? v : null);
            return new UbuntuManifests([.. manifests.Select(m => m.Series).OrderByDescending(ubuntu.Rank).ThenBy(s => s, StringComparer.Ordinal)], [.. packages]);
        });

    /// <summary>Every Published entry of <paramref name="source"/> in a known <paramref name="archive"/>, across all series and pockets, following <c>next_collection_link</c>.</summary>
    public Task<List<ArchivePublication>> GetPublicationsAsync(string archive, string source) =>
        cache.GetOrFetchAsync($"lp:published:{archive}:{source}", Ttl, async () =>
        {
            var all = new List<ArchivePublication>();
            string? url = $"{Api}{ArchivePaths[archive]}?ws.op=getPublishedSources&source_name={Uri.EscapeDataString(source)}&exact_match=true&status=Published";
            // shortcut: stops after MaxPages pages (75 entries each), raise it if a package ever has more publications.
            for (var page = 0; url is not null && page < MaxPages; page++)
            {
                if (!url.StartsWith(Api, StringComparison.Ordinal))
                    throw new HttpRequestException($"Launchpad sent a next page outside {Api} for {source}.");
                var c = await GetAsync<LpCollection>(url, archive == "ubuntu" ? source : $"{source} in {archive}");
                all.AddRange(c.Entries.Select(e => new ArchivePublication(archive,
                    e.DistroSeriesLink[(e.DistroSeriesLink.LastIndexOf('/') + 1)..], e.Pocket, e.SourcePackageVersion, e.DatePublished)));
                url = c.NextCollectionLink;
            }
            return all;
        });

    /// <summary>Open bug tasks on the Ubuntu source package (Launchpad's default searchTasks statuses).</summary>
    public Task<int> GetOpenBugsAsync(string source) =>
        cache.GetOrFetchAsync($"lp:bugs:{source}", Ttl, () =>
            GetAsync<int>($"{Api}ubuntu/+source/{Uri.EscapeDataString(source)}?ws.op=searchTasks&ws.show=total_size", $"{source} bugs"));

    /// <summary>Publications from the archives the manifests name, bug count (active only) and upstream in parallel; any failure fails the whole row.</summary>
    public async Task<ArchivePackageView> GetViewAsync(UbuntuPackage p, IReadOnlyList<string> series)
    {
        var pubs = Task.WhenAll(p.ArchiveBySeries.Where(x => series.Contains(x.Key) && ArchivePaths.ContainsKey(x.Value))
            .Select(x => x.Value).Distinct().Select(a => GetPublicationsAsync(a, p.Source)));
        var index = snaps.GetReleasesIndexAsync();
        var bugs = p.Eol ? null : GetOpenBugsAsync(p.Source);
        await Task.WhenAll(pubs, index, bugs ?? Task.CompletedTask);
        var upstream = index.Result.FirstOrDefault(c => c.ChannelVersion == p.Channel);
        return new(p, upstream, bugs?.Result, ArchiveHealth.Evaluate(p, [.. pubs.Result.SelectMany(x => x)], upstream, series,
            options.Value.Archive!.VersionRegex, Today));
    }

    async Task<T> GetAsync<T>(string url, string what)
    {
        await Gate.WaitAsync();
        try
        {
            using var r = await httpFactory.CreateClient("public").GetAsync(url);
            if (!r.IsSuccessStatusCode)
                throw new HttpRequestException($"Launchpad returned {(int)r.StatusCode} for {what}.");
            return (await r.Content.ReadFromJsonAsync<T>(GitHubClient.Json))!;
        }
        finally { Gate.Release(); }
    }
}

public record LpCollection(List<LpSourcePublication> Entries, string? NextCollectionLink);
public record LpSourcePublication(string DistroSeriesLink, string Pocket, string SourcePackageVersion, DateTimeOffset DatePublished);
public record ReleaseManifestEntry(string ChannelVersion, string SupportPhase, string? EolDate, string SourcePackageName, string Archive);
