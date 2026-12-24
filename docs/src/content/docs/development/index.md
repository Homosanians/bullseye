---
title: Building and testing
---

Bullseye is one repository that holds the server, the web app, the tools, the design system and this documentation.

## Repository layout

| Path | Content |
| --- | --- |
| `src/` | The server, C# on .NET 10 |
| `tests/` | Unit tests and component tests |
| `tools/` | `CameraSim`, `GapCheck`, `CameraProbe` and `talk-probe` (plays test phrases on a camera's speaker; see [Sound](../sound.md#when-the-voice-comes-out-garbled)), and `gate/`, the scripts that measure a feature on a real server (see [Measuring faces on your cameras](./measuring-faces.md)) |
| `web/` | The web app: Vite, React and TypeScript |
| `design-system/` | Design tokens, component styles and a specimen page. The web app builds from the tokens. |
| `docs/` | This documentation site |

The projects under `src/`:

| Project | Content |
| --- | --- |
| `Bullseye.Media.Host` | The recorder process |
| `Bullseye.Media.Ingest.Rtsp` | Receiving streams over RTSP |
| `Bullseye.Media.Recording` | Cutting a stream into segments |
| `Bullseye.Media.Mp4` | Writing and reading fragmented MP4 |
| `Bullseye.Media.Storage` | Storing segments as files |
| `Bullseye.Media.Retention` | The retention planner. A library; the recorder does not use it yet. |
| `Bullseye.Media.Domain` | Shared media types: frames, timelines, segment paths, the cache of recent video |
| `Bullseye.Control.Onvif` | The ONVIF client and discovery |
| `Bullseye.Control.Domain` | Settings and access rules. A library; no process uses it yet. |
| `Bullseye.Diagnostics` | Log rules and the redaction of secrets |

## What you need

- The .NET SDK named in `global.json` (10.0).
- Docker, for the simulated cameras and the component tests.
- Node 24, for the web app and this site.
- `ffprobe`, only for some component tests.
- To build the image: the detector model files, which are assets of a release of this repository. `bash deploy/fetch-models.sh` downloads them into `models/`, with no sign-in. Every image build needs them there first.

## Build and test the server

Run these in the repository root.

```bash
dotnet build Bullseye.slnx
dotnet test Bullseye.slnx
```

- The build treats warnings as errors.
- `dotnet format Bullseye.slnx --verify-no-changes` checks the formatting, as CI does.

There are two test projects:

| Project | What it tests | Needs |
| --- | --- | --- |
| `tests/Bullseye.Tests.Unit` | The logic of every project, without a real camera or the simulator | Nothing |
| `tests/Bullseye.Tests.Component` | The recorder and the RTSP receiver against simulated cameras | The [camera simulator](./camera-simulator.md) running |
| `tests/Bullseye.Tests.E2E` | The whole image through its public API | `deploy/e2e.sh`, below |

Without the simulator, the component tests that need it skip themselves and say why. Set `BULLSEYE_CAMERASIM_REQUIRED=1` to make a missing simulator a failure, as CI does. The end-to-end test does nothing unless `deploy/e2e.sh` runs it.

## The end-to-end test

```bash
bash deploy/fetch-models.sh
docker buildx build --load --tag bullseye:dev .
bash deploy/e2e.sh bullseye:dev
```

The script starts the simulator (Compose project `bullseye-sim`; one that is already running is used and left running) and the image from `deploy/docker-compose.yml` with `deploy/docker-compose.e2e.yml` (project `bullseye-e2e`, HTTPS on port 28443). The test then signs in, adopts a simulated camera by its address, and checks the recordings with the gap checker, the live socket, playback, health, and that removing the camera keeps its footage. The script then checks that the sign-in throttle tells two containers apart, and stops Bullseye while a camera records: it must stop in order within the compose file's 30 s and leave no segment cut short. It removes both projects at the end. The recordings are written to `.e2e/`; a failed run keeps them there.

## Run your build on your own machine

All of Bullseye built from this checkout, for trying a change by hand:

```bash
bash deploy/fetch-models.sh
BULLSEYE_VERSION=0.0.0-dev docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.dev.yml up --build --detach
```

The installed compose file's image line needs a `BULLSEYE_VERSION` before the dev file replaces the image; any value will do here, or set it in `deploy/.env`.

Then open `https://localhost:8443` and accept Bullseye's own certificate once. Plain HTTP on port 8080 redirects to it.

`deploy/docker-compose.dev.yml` adds two things to the installed compose file:
- it builds the image (`bullseye:dev`) from the `Dockerfile` instead of pulling it;
- it publishes 8443 and 8080, so it needs no administrator rights and leaves 443 and 80 alone. Set `BULLSEYE_DEV_HTTPS_PUBLISH` or `BULLSEYE_DEV_HTTP_PUBLISH` to move them.

It runs as its own Compose project, `bullseye-dev`, with its own volumes, so it never touches an installed Bullseye. Every other setting is the installed one, read from a `.env` beside the compose files as usual.

To stop it, run `down` with the same two `-f` options. Add `--volumes` to forget its database and recordings as well.

### On a machine on the LAN

`deploy/lan.sh` builds a commit and runs it on another machine over SSH (its header lists the commands). `bash deploy/lan.sh update` builds `origin/main`, fetched first, so what runs is what was merged; give it `HEAD`, a branch or a commit to run something else (`bash deploy/lan.sh update HEAD`). Only committed code is built. It gives every compose call the version `0.0.0-lan` itself. To run compose by hand on that machine, from its `bullseye-lan` directory, give the version too: `BULLSEYE_VERSION=0.0.0-lan docker compose --env-file .env -f src/deploy/docker-compose.yml -f src/deploy/docker-compose.lan.yml ps`.

## Record from the simulator

This runs the whole recording path on your machine without a real camera.

1. Start the simulated cameras:

   ```bash
   docker compose -f tools/CameraSim/compose.yaml up --detach --wait
   ```

2. Start the recorder with the example configuration. It records two cameras, main and sub, into `recordings/`:

   ```bash
   dotnet run --project src/Bullseye.Media.Host -- tools/CameraSim/recorder.example.json
   ```

3. Let it run for a few minutes, then stop it with Ctrl+C. It completes the open segments first.

4. Check what it recorded:

   ```bash
   dotnet run --project tools/GapCheck -- recordings
   ```

5. Stop the simulator:

   ```bash
   docker compose -f tools/CameraSim/compose.yaml down --volumes
   ```

[Recorder configuration](../configuration/index.md) explains the configuration file, and [Checking recordings](../recording/gapcheck.md) the gap checker's output.

## Continuous integration

Every pull request, every merge to `main` and every release run the checks below on GitHub Actions. They are defined in `.github/workflows/`.

### Where the jobs run

| What triggers it | Runner | Why |
| --- | --- | --- |
| A pull request from a branch of this repository (`pull_request.yml`, `docs.yml`) | The project's self-hosted runner | It has Docker, the simulated cameras and warm caches, and costs nothing per minute. |
| A pull request from a fork (`pull_request_fork.yml`) | GitHub-hosted, `ubuntu-24.04` | A fork's code never runs on the self-hosted runner. |
| A merge to `main` (`main.yml`, `staging.yml`) | GitHub-hosted, `ubuntu-24.04` | Hosted runners are free for a public repository, several jobs run at once, and the self-hosted runner stays free for pull requests. |
| A build of `main` started by hand (`publish.yml`) | The self-hosted runner, and `ubuntu-24.04-arm` for the arm64 smoke | The same reasons. The `edge` image is built there. The arm64 smoke needs a real arm64 machine: in the self-hosted runner's container, QEMU cannot start arm64 programs. |
| A version tag, a release (`publish.yml`) | GitHub-hosted runners: `ubuntu-24.04`, and `ubuntu-24.04-arm` for the arm64 smoke | A release is built, checked, signed and drafted on a clean machine. |

Every job of `pull_request.yml` and `docs.yml` checks that the pull request's branch is in this repository, so the self-hosted runner never runs a fork's code. A fork's pull request gets the light checks of `pull_request_fork.yml` instead. No workflow uses `pull_request_target`.

A fork can change the workflow files in its own pull request, so the check is backed by a repository setting: under Settings, Actions, General, the approval for fork pull request workflows must be **Require approval for all external contributors**. GitHub's default holds only first-time contributors. A maintainer approves a run only after reading the pull request's changes under `.github/`.

The release jobs read nothing that only the self-hosted runner has. A tag builds its images with no cache at all; main builds with GitHub's cache (`type=gha`), which the self-hosted runner fills.

Before the first real release, push a throwaway prerelease tag (`vX.Y.Z-rc.N`) as a rehearsal: it runs every release job on the hosted runners and makes a draft prerelease, which is then deleted with its tag.

### `checks.yml`, the full checks

One list of jobs, which three workflows call. A check added here runs in all three.

| Called by | When | If a check fails |
| --- | --- | --- |
| `pull_request.yml` | A ready pull request from a branch of this repository, and each push to it | Fix it before the merge. |
| `main.yml` | Each merge to `main` | `main` is broken, and so may be the staging build of that commit, which does not wait for the checks. Fix `main` first. |
| `publish.yml` | A release tag or a candidate, not a staging build | No draft release is made. |

A pull request or a merge that changes only `docs/`, `internal/` or Markdown files does not run them.

A pull request's run is cancelled when it is merged, so `main.yml` checks what the merge made of `main`. Each merge has its own run, and none is cancelled for a newer one: the first red run names the merge that broke it. If a test failed only because the machine was slow, open the run's page and choose **Re-run failed jobs**. For a release, that also makes the draft once the checks pass. Do it within 7 days: the files of the release are kept that long.

The images of a release are built beside the checks and pushed under their own version number, such as `1.2.3`, before the checks end. If the checks fail, that image stays in the registry, but no release names it, no server is offered it, and `latest` does not move.

| Job | What it does |
| --- | --- |
| .NET - Format, Build, Test | Checks the formatting, builds in Release, and runs the unit tests. |
| CameraSim - Smoke | Starts the simulator, checks every simulated stream, and runs the component tests against it. A missing simulator is a failure here. |
| Image - Build and smoke | Builds the image and checks it without a camera: healthy, both processes restarted alone, a clean stop. |
| E2E - Image with CameraSim | Builds the image and runs [the end-to-end test](#the-end-to-end-test). |
| Web - Lint | ESLint and the Prettier check. |
| Web - Test | The web unit tests, the production build, and a check that the build holds neither the API mock nor the component gallery. The unit tests include the check that the web app's copy of the design tokens equals `design-system/tokens.css`. |
| Web - E2E Tests | Builds the web app with the mocked API and drives it in a browser with Playwright. |

### `docs.yml`

Runs for pull requests that touch `docs/`. It installs the pinned dependencies and builds this site. A broken link fails the build. Nothing is deployed.

### `pull_request_fork.yml`

Runs for every ready pull request from a fork, on a GitHub-hosted runner, with read-only rights and no secrets. For a pull request from this repository its jobs are skipped.

| Job | What it does |
| --- | --- |
| Fork - .NET format, build, unit tests | The formatting check, the Release build and the unit tests, as the .NET job of `checks.yml`. |
| Fork - Web lint, test, build | ESLint and Prettier, the web unit tests and the production build. |
| Fork - Docs build | Builds this site when the pull request touches `docs/`. |

There is no simulator, image or end-to-end test for a fork. A maintainer who wants them pushes the change, once read, to a branch of this repository and opens a pull request from it.

### `publish.yml`

Runs for a version tag: `v1.2.3` for a release, `v1.2.3-rc.1` for a candidate, and `v1.2.3-staging.45`, which `staging.yml` makes for a merge to `main`. A maintainer can also make a development build of `main` (`edge`) by hand: **Actions**, **Publish image**, **Run workflow**, or `gh workflow run publish.yml`. Started from any other branch, it does nothing. [Updating](../updating.md) says which image tags each one publishes.

| Job | Runs for | Runner | What it does |
| --- | --- | --- | --- |
| Image - Build and push | `main`, a tag | Self-hosted for `main`, `ubuntu-24.04` for a tag | Builds the image and the updater image for amd64 and arm64 and pushes them to GHCR. |
| Image - Sign | `main`, a tag, once the repository is public | The same | Signs both pushed digests with cosign, keyless. |
| Image - arm64 smoke | `main`, a tag | `ubuntu-24.04-arm`, natively. Hosted arm64 runners are free for a public repository only; while the repository is private, the repository variable `BULLSEYE_ARM64_SMOKE` is `off`. | Starts the arm64 image and checks `--version` and `--health`. |
| Release - Assets | A tag | `ubuntu-24.04` | Makes `release.json`, the compose file, the environment template, `install.sh` and `SHA256SUMS`. |
| Release - Sign the checksums | A tag, once the repository is public | `ubuntu-24.04` | Signs `SHA256SUMS` with cosign, keyless. |
| Checks | A release tag or a candidate | `ubuntu-24.04` | The [full checks](#checksyml-the-full-checks), beside the build. The draft waits for them. |
| Release - Draft | A tag | `ubuntu-24.04` | Drafts the GitHub release with the assets, as Latest unless it is a prerelease or a newer version is Latest already. A maintainer publishes it. A staging build is published at once. |
| Release - Move the version's tags | A tag | `ubuntu-24.04` | Points `latest`, `X.Y`, `X` or `staging` at the checked digest. |
| Release - Remove old staging builds | A staging tag | `ubuntu-24.04` | Removes the releases and tags of the staging builds beyond the newest ten. Their images stay. |

### `staging.yml`

Runs for each merge to `main` that touches more than documentation and tests, on `ubuntu-24.04`. It tags the commit `vX.Y.Z-staging.N` and starts `publish.yml` on that tag, so a staging build is built and signed exactly as a release is. One staging build runs at a time, and only the newest waits.

- `X.Y.Z` is the newest release's version with its last number one up, and `N` is the number of commits on `main`.
- If a build failed before its release was out, run its **Staging build** again: the tag stays the same. Once the release is out, it does nothing: a published build never changes.
- To check how tags are counted and which are removed, run `bash deploy/release/release-tags.test.sh`.
- Tag a release on the commit of the newest staging build, or a later one. From an older commit, staging servers are offered a release with older code than they run; when their database is newer than it knows, the updater refuses it.
- A merge to `main` reaches staging servers at once. Keep unfinished work on its branch, or behind a setting that is off.

### Rules the workflows follow

- Every action is pinned by its commit, with the version in a comment.
- Workflows get read-only access to the repository, and the checkout does not keep credentials. A job that pushes images, signs or drafts a release gets only that right, in that job.
- The self-hosted runner never runs code from a fork's pull request.
- A new push to a pull request cancels the run in progress. A run of `main` is never cancelled.
- Test results and browser reports are uploaded only when a job fails.
