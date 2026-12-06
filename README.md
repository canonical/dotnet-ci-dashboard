# .NET CI Dashboard

Status of the .NET team's CI on Ubuntu, Canonical-branded with [Vanilla Framework](https://vanillaframework.io) (same shell as [dotnet-stats](https://github.com/canonical/dotnet-stats)).

## Views

| Route | Shows |
|---|---|
| `/` | **.NET Packages Daily Build** — [`canonical/toolchains-ci` · `dotnet-packages-daily.yml`](https://github.com/canonical/toolchains-ci/actions/workflows/dotnet-packages-daily.yml). Matrix of .NET version × Ubuntu release with the Prepare → Build → Test stages per cell. |
| `/pipelines/vmr` | **.NET VMR Daily Build** — `canonical/toolchains-ci` · `dotnet-daily.yml`, Build and Test per cell. |
| `/snaps/{name}` | Upstream releases/commits against what is published in the Snap Store, plus the snap repo's CI runs (`?workflow=<id>&run=<id>` shows jobs and steps). |
| `/healthz` | Health check. |

For every stage cell, the dashboard shows:
- the status, the duration and a link to the job log
- the step that failed
- the artifact and its size, or a note that it has expired
- earlier attempts, when a job was re-run

A job that failed only because it could not download an earlier stage's artifact is shown as **Blocked**, not Failure. Each page also has a summary per stage and a strip of recent runs. Pass `?run=<id>` to view an older run.

## Configuration

Everything lives in `appsettings.json`, and any value can be overridden with environment variables (e.g. `GitHub__Token`).

- `GitHub:Token` — optional but recommended. Without it GitHub allows 60 requests/hour.
  - Use a fine-grained token with **Public repositories (read-only)** access. It is used for `canonical/toolchains-ci`, the snap repos and the upstream projects.
  - Set it with `dotnet user-secrets set "GitHub:Token" "<token>"` or `GitHub__Token`. Never commit it. `appsettings.Development.json` is gitignored.
- `Dashboard:Pipelines` — workflows shown as matrices.
  - The first one is the home page.
  - Each stage maps a job-name prefix (the text before ` (matrix, values)`) to an optional artifact name template (`{v}`, `{codename}`, `{run}`).
  - `BlockedSteps` lists the steps whose failure means "upstream failed".
- `Dashboard:Snaps` — snaps to track: Store name, packaging repo, upstream repo and branch.

GitHub and Snap Store responses are cached in memory for 5 minutes.

Host requirement: `/usr/share/distro-info/ubuntu.csv` (package `distro-info-data`). It is used to map `ubuntu:22.04` to `jammy` for VMR artifact names.

## Running

```bash
cd src/Canonical.DotNet.Ci.Dashboard
dotnet run            # http://localhost:5199
dotnet test ../../Canonical.DotNet.Ci.slnx
```

## Structure

- `Services/PipelineService.cs` — turns a workflow run's jobs and artifacts into the matrix. It holds the job-name parsing, status, artifact and retry logic.
- `Services/GitHubClient.cs` — cached GitHub REST GETs.
- `Services/SnapStoreService.cs` — public Snap Store API (`api.snapcraft.io`).
- `Components/Pages/Pipeline.razor`, `Snap.razor` — the two page types.
- `Components/Layout/MainLayout.razor` — Vanilla application layout.
- `tests/` — xUnit tests for the parsing logic, using real job and artifact names.

Pages use static server-side rendering with streaming. There is no SignalR circuit, so the app works behind any HTTP ingress and can run several replicas.
