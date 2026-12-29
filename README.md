# .NET CI Dashboard

Build status of Canonical's .NET CI: the daily .NET packages and VMR pipelines in
[`canonical/toolchains-ci`](https://github.com/canonical/toolchains-ci), the
.NET release metadata generation in
[`canonical/dotnet-release-file-generator`](https://github.com/canonical/dotnet-release-file-generator),
and the health of every Canonical .NET snap (NetCoreDbg, MSBuild Structured Log Viewer,
.NET, PowerShell, Cake and the .NET content snaps). It looks like
[dotnet-stats](https://github.com/canonical/dotnet-stats).

## Stack

- .NET 10, Blazor **static server-side rendering** with stream rendering. There is no
  SignalR websocket and every view is a plain link, so deep links work and it runs
  behind any HTTP ingress.
- [Vanilla Framework](https://vanillaframework.io) 4.55.0 and, on history pages,
  Plotly 2.35.2, both loaded by the browser from their CDNs. No npm or SCSS build.
- Data is read live from the GitHub REST API and the public Snap Store API
  (`api.snapcraft.io`) and kept in memory: 5 minutes for run lists, 24 hours for
  jobs and artifacts of completed runs.

## Pages

| URL | What it shows |
|---|---|
| `/` | CI health and release health summaries, an automation table (latest run, age, matrix totals per pipeline) and a published-releases table (health, stable/edge, last publish, signals per snap) |
| `/pipelines/{slug}` | Latest run: version × Ubuntu release matrix, per-stage status, logs, artifacts with sizes (run summary and recent runs only for run-only pipelines) |
| `/pipelines/{slug}?run={id}` | Same, for an older run |
| `/pipelines/{slug}?run={id}&cell={version}-{codename}` | Side panel with every attempt of that cell |
| `/pipelines/{slug}/history?runs=N` | Outcome grid and duration chart over the last N runs (default 20, max 50); a table of runs for run-only pipelines |
| `/snaps` | One row per snap: stable/edge/other channels, last publish, upstream, health signals, open issues, links |
| `/snaps/content` | The .NET content snaps (runtime, ASP.NET Core runtime, SDK) per .NET version: stable and edge versions and build status; EOL versions listed separately |
| `/snaps/{name}` | Store summary and license, every channel with its architectures, upstream releases vs `latest/stable`, upstream commits vs `latest/edge` (when edge is versioned with a commit sha) |
| `/snaps/{name}/history?workflow={id}&run={id}` | Snap repo workflow runs, one run expanded with jobs and steps |
| `/healthz` | Health check (200 `Healthy`) |

"Blocked" means the job failed at one of the pipeline's `BlockedSteps` (for example
`Download source package artifact`): an upstream stage failed, not this one.

### Overview health

The overview's CI health is the worst pipeline signal and its release health the worst
`Dashboard:Snaps` row (content snaps stay on `/snaps/content` and do not count).

| Pipeline result | Signal |
|---|---|
| Latest run or any matrix cell failed | red |
| Latest run or a cell cancelled or blocked | amber |
| GitHub could not be read, no runs, or a finished matrix run with no cell matching the `JobPattern`s ("No matching cells") | amber |
| Run or a cell in progress or skipped | blue |
| Run and every cell passed | green |

A source outage is amber, never red: it is not a broken build. While rows are still
loading, and when no snaps are configured, the summary is blue, never green. Run age is
shown but does not change the signal, because release workflows can run rarely; snap
Freshness (below) covers staleness. The overview does not fetch issue counts.

The old routes (`/vmr-daily`, `/netcoredbg-snap`, `/msbuild-viewer-snap` and their
`/history` pages) redirect permanently to the new ones.

## GitHub token

Without a token GitHub allows 60 requests per hour, which runs out quickly. Create a
[fine-grained token](https://github.com/settings/personal-access-tokens/new) with
**Public repositories (read-only)** access. That covers Actions on
`canonical/toolchains-ci` and the snap repos. Then use either:

```bash
export GitHub__Token=github_pat_...
# or
dotnet user-secrets set "GitHub:Token" "github_pat_..." --project src/Canonical.DotNet.Ci.Dashboard
```

The overview makes one run-list call per pipeline (plus jobs and artifacts for matrix
pipelines) and two per snap. The `/snaps` page alone makes about three GitHub calls per snap (latest runs, upstream
releases, issue count search) plus two for the content snaps repo, cached for 5 minutes
(issue counts for 24 hours). That fits easily in an authenticated budget, not in the
anonymous one. When the limit is hit, each row shows its own error notice.

Never commit a token. `appsettings.Development.json` is gitignored if you prefer a
local file.

## Running

Requires the .NET 10 SDK and the `distro-info-data` package
(`/usr/share/distro-info/ubuntu.csv`). The CSV maps `ubuntu:22.04` to `jammy`, which
is needed for codenames, release ordering and VMR artifact names. Without it,
releases stay numeric and a warning is logged at startup.

```bash
sudo apt install distro-info-data   # usually already installed on Ubuntu
dotnet run --project src/Canonical.DotNet.Ci.Dashboard
```

Then open http://localhost:5199, and check `curl -fsS localhost:5199/healthz`.

## Tests

```bash
dotnet test Canonical.DotNet.Ci.slnx
```

The unit tests use real GitHub and Snap Store JSON saved under
`tests/Canonical.DotNet.Ci.Dashboard.Tests/Fixtures/`. The smoke tests start the app
with fake HTTP handlers, so they need no network access or token.

## Adding a pipeline or snap

Everything is configured in `src/Canonical.DotNet.Ci.Dashboard/appsettings.json`
under `Dashboard`, and can be overridden with environment variables such as
`Dashboard__HistoryRuns=30`. `Dashboard:Toolchain` (here `.NET`) is required: it names
the toolchain in page titles, the navigation and matrix labels. Pipeline slugs and snap
names must be unique; the app refuses to start otherwise. With a token set, the overview
data is reloaded in the background every `Dashboard:WarmupMinutes` (default 4, `0` disables).

```jsonc
{
  "Slug": "packages",                         // URL: /pipelines/packages
  "Title": ".NET packages daily",
  "Repository": "canonical/toolchains-ci",
  "Workflow": "dotnet-packages-daily.yml",    // workflow file name
  "MainVersion": "11",                        // what a "main" branch maps to (optional)
  "MajorVersionOnly": true,                   // collapse versions to their first integer (default false)
  "Stages": [
    {
      "Name": "Build",
      // regex over the job name; must have the named groups "version" and "release"
      "JobPattern": "^Build \\.NET source package \\((?<release>[^,]+), (?<version>[^)]+)\\)$",
      // optional artifact name; {v}, {codename} and {run} (run id) are substituted
      "Artifact": "dotnet{v}-{codename}-deb-packages"
    }
  ],
  "BlockedSteps": [ "Download source package artifact" ]
}
```

The captured `version` is used as is, except `main`, which becomes `MainVersion`. With
`MajorVersionOnly` it is reduced to its first integer (`release/10.0.1xx`, `v10.0.100`,
`dotnet10` all become `10`), which the two .NET matrix pipelines use. Leave it off for
toolchains whose minor version matters (Python `3.12`, Go `1.23`, Rust `1.85`), or their
cells merge. Numeric versions sort newest first (`3.12` before `3.9`), then other
labels (`nightly`) alphabetically. Releases become codenames (`24.04:noble` and
`docker.io/library/ubuntu:24.04` both become `noble`). Jobs that match no stage are
ignored. A broken regex stops the app at startup with a message naming the stage.

Every pipeline page uses the newest **non-PR** run of the workflow, on any branch and
from any other event (push, schedule, manual), as the snap Build signal does. Pull
request runs never appear, on the overview or in history.

A pipeline with `"Stages": []` is run-only, for workflows without a version × release
matrix such as the release file generator. Its pages show the latest run, recent runs
and a run-level history table; jobs and artifacts are not fetched.

```jsonc
{
  "Slug": "release-file-generator",
  "Title": "Release file generator",
  "Description": "Generates and publishes .NET release metadata files.",
  "Repository": "canonical/dotnet-release-file-generator",
  "Workflow": "generate-releases-file.yaml",
  "Stages": []
}
```

A snap needs `Name` (store name, not `content`), `Title` and `Repository` (the snap's
GitHub repo). Optional fields:

- `Upstream` (owner/repo) and `UpstreamBranch`: leave both out for a snap with no
  upstream project, such as `dotnet`. The upstream cards and signal are then hidden.
- `Workflows`: workflow file names that count for the Build signal, for repos that hold
  several snaps (`powershell-stable.yaml`). Empty means every workflow except `dynamic/*`.
- `TrackPrereleases`: compare stable with upstream pre-releases too.
- `Streams`: for one product published as several release lines across tracks and
  snaps. PowerShell has three: Stable (`powershell` `latest/*`), LTS (`powershell`
  `lts/*`) and Preview (`powershell-preview` `latest/*`). Each stream has `Title`,
  `Snap`, `Track`, `Workflow` and `BuildInfo`, the Microsoft buildinfo URL that
  `canonical/powershell-snaps` itself uses to decide what to publish. The product gets
  one sidebar entry, one `/snaps` row and a "Release streams" table instead of the
  channels and upstream release cards.

Edge versions are matched to upstream commits when they are a commit sha: `9744e1f`,
`git.fa072e0` or `0.1.2+git.4a99071`.

The content snaps are one group. Only the repo and the display text per snap prefix are
configured; everything else is read live:

- Versions: the repo's `snaps/{prefix}-{NN}` directories (GitHub contents API), so
  `dotnet-sdk-80` is .NET 8.0.
- Supported or EOL: `support-phase` and `eol-date` from Microsoft's
  [releases index](https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json),
  cached 24 hours. A version missing from the index counts as supported.
- Workflow: the repo's `dotnet-{NN}.yaml`, from its workflow list. "Latest run" is the newest
  run of that workflow of any event, as on GitHub's workflow page.
- A snap name that is not in the store (such as `dotnet-sdk-70`) shows "—".

```jsonc
"ContentSnaps": {
  "Repository": "canonical/dotnet-content-snaps",
  "Kinds": [ { "Prefix": "dotnet-sdk", "Title": ".NET SDK", "Description": "Builds .NET apps." } ]
}
```

### Snap health signals

Each `/snaps` row shows separate traffic lights; the row status is the worst one.
Thresholds are constants in `Services/SnapHealth.cs`.

| Signal | Rule |
|---|---|
| Build | Latest non-PR run of each tracked workflow (last 50 runs of the repo): any failure is red, any in progress is blue |
| Build | A cancelled latest run is amber; failure wins over cancelled, cancelled over in progress |
| Upstream | Only with `Upstream`: `latest/stable` equal to the highest upstream release is green, otherwise amber. Pre-releases are skipped unless `TrackPrereleases`. With `Streams`: each stream's `{Track}/edge` must equal its buildinfo `ReleaseTag` |
| Promotion | Per track (per stream with `Streams`), edge published more than 14 days after stable with a different version is amber. No stable channel at all is amber. With `Streams`, a newer edge inside the 14 days is blue ("awaiting promotion") |
| Freshness | Last publish on any channel: up to 90 days green, up to 180 days amber, older red |

If the upstream releases or the issue count cannot be read, the row gets an amber
signal saying so instead of an error. "Open issues" comes from the search API
(`is:issue is:open`, cached 24 hours, one search call per snap; search allows 30 requests
per minute with a token). If search fails it falls back to GitHub's `open_issues_count`,
shown as "issues + PRs" because it includes pull requests. The content snaps row uses Build over the supported
versions' workflows and Freshness of the stalest supported snap.

## Reusing for another toolchain

One deployment monitors one toolchain. To run it for Rust, Python, Java or Go, copy the
app and replace the `Dashboard` section; no code changes are needed. The .NET
configuration is the reference.

Checklist:

1. Set `Toolchain` (`"Python"`). Titles become "Python CI", matrix rows "Python 3.12".
2. Add one pipeline per GitHub Actions workflow file. The matrix is fixed to two axes,
   toolchain version × Ubuntu release; other axes (architecture, OS) are not supported.
3. Name matrix jobs so one regex per stage captures both axes, for example
   `test (24.04, 3.12)` with `^test \((?<release>[^,]+), (?<version>[^)]+)\)$`. The
   release may be `24.04`, `24.04:noble` or `docker.io/library/ubuntu:24.04`; codenames
   need `distro-info-data` on the host, otherwise they stay numeric and codename-based
   artifact templates do not match.
4. Leave `MajorVersionOnly` off unless versions are spelled several ways within one
   major (as .NET's `release/10.0.1xx` and `dotnet10`).
5. List setup steps that only fail because an earlier stage failed in `BlockedSteps`.
6. Add one snap per Snap Store product. Publish new builds to `latest/edge` and promote
   to `latest/stable`; the health rules (14-day promotion lag, 90/180-day freshness)
   are the same for every toolchain.
7. Check the result against your real job names, branches and channels before relying
   on it.

Examples of the parts that differ:

```jsonc
// .NET: versions spelled several ways, collapsed to the major
{ "Toolchain": ".NET", "Pipelines": [ { "Slug": "packages", "MajorVersionOnly": true,
  "Stages": [ { "Name": "Build", "JobPattern": "^Build \\.NET source package \\((?<release>[^,]+), (?<version>[^)]+)\\)$" } ] } ] }
// Python: job "test (24.04, 3.12)" -> row "Python 3.12", column "noble"
{ "Toolchain": "Python", "Pipelines": [ { "Slug": "cpython", "Title": "CPython daily",
  "Repository": "canonical/toolchains-ci", "Workflow": "python-daily.yml",
  "Stages": [ { "Name": "Test", "JobPattern": "^test \\((?<release>[^,]+), (?<version>[^)]+)\\)$" } ] } ] }
// Go: "build (noble, 1.23)" -> "Go 1.23"; Rust: "build (noble, 1.85)" -> "Rust 1.85";
// a "nightly" or "main" channel stays a row of its own (or set MainVersion).
{ "Toolchain": "Go", "Pipelines": [ { "Slug": "go", "Repository": "canonical/toolchains-ci", "Workflow": "go-daily.yml",
  "Stages": [ { "Name": "Build", "JobPattern": "^build \\((?<release>[^,]+), (?<version>[^)]+)\\)$" } ] } ] }
// Java: "openjdk-21 on 24.04" -> "Java 21"
{ "Toolchain": "Java", "Pipelines": [ { "Slug": "openjdk", "Repository": "canonical/toolchains-ci", "Workflow": "openjdk-daily.yml",
  "Stages": [ { "Name": "Build", "JobPattern": "^openjdk-(?<version>\\d+) on (?<release>[\\d.]+)$" } ] } ] }
```

Not portable: `ContentSnaps` (reads Microsoft's .NET releases index and the
`dotnet-content-snaps` layout) and snap `Streams` with `BuildInfo` (Microsoft's
PowerShell buildinfo files). Leave them out for other toolchains. Only GitHub Actions and
the Snap Store are supported as sources.

## Deployment notes

- The app trusts `X-Forwarded-*` headers from any proxy, which is fine behind the
  ingress. Restrict `KnownProxies` in `Program.cs` if it is exposed directly.
- There is no HTTPS redirect: TLS is expected to end at the ingress.
- History pages read GitHub on demand. The only persistent storage is optional: when
  `Dashboard:Snapshots:Path` is set (it is `data/snapshots` in the Development launch profile),
  a snapshot of pipeline, snap and archive state is appended every `IntervalMinutes` (default 30, minimum 5)
  to `{Path}/{yyyy-MM}.jsonl`. Nothing prunes these files. `/trends?days=30|90|365` charts them
  (pass rate, duration, archive lag, time in -proposed, snap promotion lag, open bugs).
