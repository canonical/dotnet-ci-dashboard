# .NET CI Dashboard

Build status of Canonical's .NET CI: the daily .NET packages and VMR pipelines in
[`canonical/toolchains-ci`](https://github.com/canonical/toolchains-ci), and the
NetCoreDbg and MSBuild Structured Log Viewer snaps. It looks like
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
| `/` | One card per pipeline (latest run and passed/failed/blocked cells) and per snap (stable/edge versions) |
| `/pipelines/{slug}` | Latest run: version × Ubuntu release matrix, per-stage status, logs, artifacts with sizes |
| `/pipelines/{slug}?run={id}` | Same, for an older run |
| `/pipelines/{slug}?run={id}&cell={version}-{codename}` | Side panel with every attempt of that cell |
| `/pipelines/{slug}/history?runs=N` | Outcome grid and duration chart over the last N runs (default 20, max 50) |
| `/snaps/{name}` | Upstream releases vs `latest/stable`, upstream commits vs `latest/edge` |
| `/snaps/{name}/history?workflow={id}&run={id}` | Snap repo workflow runs, one run expanded with jobs and steps |
| `/healthz` | Health check (200 `Healthy`) |

"Blocked" means the job failed at one of the pipeline's `BlockedSteps` (for example
`Download source package artifact`): an upstream stage failed, not this one.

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
`Dashboard__HistoryRuns=30`.

```jsonc
{
  "Slug": "packages",                         // URL: /pipelines/packages
  "Title": ".NET packages daily",
  "Repository": "canonical/toolchains-ci",
  "Workflow": "dotnet-packages-daily.yml",    // workflow file name
  "MainVersion": "11",                        // what a "main" branch maps to (optional)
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

Versions are normalised to their first integer (`release/10.0.1xx`, `v10.0.100`,
`dotnet10` all become `10`). Releases become codenames (`24.04:noble` and
`docker.io/library/ubuntu:24.04` both become `noble`). Jobs that match no stage are
ignored. A broken regex stops the app at startup with a message naming the stage.

A snap needs `Name` (store name), `Title`, `Repository` (the snap's GitHub repo),
`Upstream` (owner/repo) and `UpstreamBranch`.

## Deployment notes

- The app trusts `X-Forwarded-*` headers from any proxy, which is fine behind the
  ingress. Restrict `KnownProxies` in `Program.cs` if it is exposed directly.
- There is no HTTPS redirect: TLS is expected to end at the ingress.
- There is no persistent storage. History is read from GitHub on demand.
