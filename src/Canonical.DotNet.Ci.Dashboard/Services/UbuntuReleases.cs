namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>Ubuntu version ↔ series lookup from distro-info-data.</summary>
public static class UbuntuReleases
{
    private const string CsvPath = "/usr/share/distro-info/ubuntu.csv";

    private static readonly Lazy<List<(string Version, string Series)>> All = new(() =>
        File.Exists(CsvPath) ? Parse(File.ReadLines(CsvPath)) : []);

    // CSV columns: version,codename,series,... e.g. "24.04 LTS,Noble Numbat,noble,..."
    public static List<(string Version, string Series)> Parse(IEnumerable<string> lines) =>
        lines.Skip(1)
            .Select(l => l.Split(','))
            .Where(p => p.Length >= 3)
            .Select(p => (p[0].Replace(" LTS", "").Trim(), p[2].Trim()))
            .ToList();

    public static bool Available => All.Value.Count > 0;

    public static string? SeriesOf(string version) => All.Value.FirstOrDefault(r => r.Version == version).Series;

    public static string? VersionOf(string series) => All.Value.FirstOrDefault(r => r.Series == series).Version;
}
