namespace Canonical.DotNet.Ci.Dashboard.Services;

/// <summary>Maps Ubuntu versions to codenames using distro-info-data's ubuntu.csv.</summary>
public class UbuntuReleases(string path = UbuntuReleases.DefaultPath)
{
    public const string DefaultPath = "/usr/share/distro-info/ubuntu.csv";

    // Rows in file order (oldest first): (version without " LTS", series codename, eol date).
    readonly Lazy<List<(string Version, string Codename, string Eol)>> _rows = new(() =>
        !File.Exists(path) ? [] :
        File.ReadLines(path).Skip(1)
            .Select(l => l.Split(','))
            .Where(p => p.Length >= 3)
            .Select(p => (p[0].Replace(" LTS", "").Trim(), p[2].Trim(), p.Length > 5 ? p[5].Trim() : ""))
            .ToList());

    public bool Available => _rows.Value.Count > 0;

    /// <summary>"24.04:noble" → noble, "docker.io/library/ubuntu:22.04" → jammy, unknown numbers stay numeric.</summary>
    public string ToCodename(string release)
    {
        var r = release.Trim();
        r = r[(r.LastIndexOf(':') + 1)..];
        return _rows.Value.FirstOrDefault(x => x.Version == r).Codename ?? r.ToLowerInvariant();
    }

    /// <summary>Codenames whose <c>eol</c> is after <paramref name="today"/>, newest first (includes the development series).</summary>
    public IReadOnlyList<string> Supported(DateOnly today) =>
        // ISO dates compare correctly as strings.
        [.. _rows.Value.Where(x => string.CompareOrdinal(x.Eol, today.ToString("yyyy-MM-dd")) > 0).Select(x => x.Codename).Reverse()];

    /// <summary>Position in release history (newer = higher), or -1 if unknown.</summary>
    public int Rank(string codename) => _rows.Value.FindIndex(x => x.Codename == codename);
}
