---
title: Updating
---

Bullseye runs the release named in `.env`, as `BULLSEYE_VERSION`, and changes it only when you do.
**Nothing updates on its own unless an admin chooses Install:** [automatic updates](#automatic-updates)
only notify by default. [The version check](#the-version-check) tells admins when a newer release is out.
[The updater](#the-updater), a separate container that you turn on yourself, installs a release
when an admin asks, backs up first and rolls back when the new release does not record. Without it,
an update is the few commands below.

## Which version runs

Run `docker compose exec bullseye dotnet /app/control/Bullseye.Control.Host.dll --version`. It
prints `X.Y.Z+<commit>`: the release's tag without its `v`, then the commit it was built from.
- The start-up lines of the log carry the same version for the control plane, the recorder and the
  AI service.
- The image's `org.opencontainers.image.version` label carries it without the commit.
- Staging builds say `X.Y.Z-staging.N`. Development builds of `main` say `0.0.0-edge`, and images built without a version say `0.0.0-dev`.
  One built without its commit ends in `+unknown`.

## Update by hand

1. Read the release's notes on GitHub. If they start with **Upgrade notes**, the release is
   breaking: follow those steps instead of these (see [The compose contract](#the-compose-contract)).
2. Optionally, copy the `data` volume first (see [Backups](#backups)). The update makes its own copy
   of the database when it needs one.
3. In `.env`, beside `docker-compose.yml`, set `BULLSEYE_VERSION` to the new release, for example
   `BULLSEYE_VERSION=0.2.0`.
4. Run `docker compose pull`, then `docker compose up --detach`.

Recording stops for the seconds the container restarts. `docker compose ps` shows it `healthy` once
the web page answers; then check the version as above.

`docker compose pull` alone changes nothing while `BULLSEYE_VERSION` names one release: that
release's image does not change.

### Without internet access

On a server that cannot reach the registry, carry the image across:

1. Turn off [the version check](#the-version-check) on such a server (Settings, `updates.check`):
   then no request leaves it for updates.
2. On a machine with internet access, run `docker pull ghcr.io/homosanians/bullseye:<version>`,
   then `docker save ghcr.io/homosanians/bullseye:<version> --output bullseye-<version>.tar`.
   If that machine's architecture differs from the server's, add the server's to the pull:
   `--platform linux/amd64` or `--platform linux/arm64`.
3. Carry the file to the server and run `docker load --input bullseye-<version>.tar`.
4. Set `BULLSEYE_VERSION=<version>` in `.env`.
5. Run `docker compose up --detach`. Skip `pull`: the image is already there.

The database's own copy before a migration (see [Backups](#backups)) is the backup for this path
too.

## The compose contract

`docker compose pull` fetches a new image, never a new `docker-compose.yml` or new lines for `.env`.
So the compose file says which shape it has, in its line `x-bullseye-compose: 1`: the **compose
contract**.

- **A release with the same contract** works with the compose file and `.env` you have. It needs
  only the new `BULLSEYE_VERSION`. A setting that a later release adds has a default, so a missing
  line in `.env` is not a problem.
- **A release with another contract number** changed the compose file or `.env`: a variable was
  removed or renamed, say. It is always a breaking release. Its notes start with **Upgrade notes**,
  the exact steps, and its own `docker-compose.yml` is among its files.
- Each release's `release.json` names its contract as `compose`, so tools can tell the two cases
  apart without reading the notes.
- [The updater](#the-updater) takes only a release with the same contract. One with another contract
  is always left to you.

The compose file also passes its contract to the container (`BULLSEYE_COMPOSE_CONTRACT`), and gives
it a small `updates` volume at `/updates`, which a later version check and [the updater](#the-updater)
share. Both are fixed in the compose file, not settings.

`BULLSEYE_IMAGE` in `.env`, when set, names the image whole: a mirror, or a build of your own.
`BULLSEYE_VERSION` then does not change it, but keep it set: some Compose releases stop without it.
With neither set, `docker compose` stops at once with
"Set BULLSEYE_VERSION in .env" rather than pull a release you did not choose.

## Channels and tags

Releases come on two channels:
- **stable:** the releases, `vX.Y.Z`;
- **staging:** the newest builds of `main`, `vX.Y.Z-staging.N`, for having new features before the
  next release. Now and then also a release candidate, `vX.Y.Z-rc.N`.

**How staging works.** Each change merged into `main` is built, signed and published as a staging
build, usually within half an hour. A change that touches only the documentation or the tests makes
no build, and when several changes are merged close together only the newest is sure to get one.
- **The number.** `X.Y.Z` is the last release's with its last number one up, and `N` grows with every
  change. After 0.1.0 come `0.1.1-staging.1003`, `0.1.1-staging.1004` and so on. Each build is newer
  than the last release and older than the next one, so a staging server gets the releases too.
- **What was checked.** A staging build has the same signatures, backup and rollback as a release. It
  was started once on 64-bit ARM before it was published. It may be out before the project's full
  tests have finished, and nobody has used it for long: expect more faults than in a release.
- **Going back to stable.** Choose Stable, and the server keeps the build it runs until a release
  newer than it is out. It is not taken back to an older release: a newer build may already have
  changed the database.
- **How long builds stay.** GitHub keeps the newest ten staging builds. A server on an older one
  updates as usual.
- **GPU images.** Staging builds have none, so with `BULLSEYE_VARIANT` set in `.env` the updater
  refuses a staging build and says why. Stay on stable there.

Development builds of `main`, tagged `edge`, are made by hand and are not for a server you rely on.

Every image is published for `linux/amd64` and `linux/arm64` under one name; Docker picks the
server's architecture. The arm64 image is started to check that it reports its version and answers
its health check: natively on an arm64 machine for a release, under emulation for `main`. No
end-to-end test runs on arm64, and it is not tested on ARM servers.

| Published from | Tags | Use it for |
| --- | --- | --- |
| A release, tag `vX.Y.Z` | `X.Y.Z`, `X.Y`, `latest` (and `X` from 1.0 on) | `X.Y.Z` pins one release; `X.Y` follows its fixes |
| A change merged into `main`, tag `vX.Y.Z-staging.N` | `X.Y.Z-staging.N`, and `staging` | New features before the next release |
| A release candidate, tag `vX.Y.Z-rc.N` | `X.Y.Z-rc.N`, and `staging` | Trying the next release before it is out |
| `main`, now and then, when a maintainer starts the build | `edge`, `sha-<commit>`, and `main` until 0.2 | Development builds, not for a server you rely on |

- `BULLSEYE_VERSION` takes any of these tags, since the compose file puts it after
  `ghcr.io/homosanians/bullseye:`. Prefer a full `X.Y.Z`: then an update is a change you make, not
  one a `pull` makes for you.
- A release's `X.Y.Z` tag appears first. `latest`, `X.Y`, `X` and `staging` move to it a few minutes
  later, once the release's checks have passed and, from the public release on, its image is signed.
  - They move when the release's draft is made on GitHub, not when the release page is published,
    so a `latest` pull can arrive before the release's notes are up.
  - They never move back to an older version.
- `latest` moves to each release, never to a prerelease.
- `main` is the old name of `edge`, kept until version 0.2 and then dropped. Use `edge` instead.
- The GPU images take the same tags with a suffix, `-openvino` or `-cuda` (`X.Y.Z-cuda`,
  `latest-openvino`), for x86-64 only. `BULLSEYE_VARIANT` in `.env` adds the suffix, so
  `BULLSEYE_VERSION` stays the plain version. Builds from `main` push only `edge-openvino` and
  `edge-cuda`, and only when they are made. Each GPU image is started once before it is published; one that fails to
  build or start is left out of that release (`release.json` names no digest for it, and its tags do not move), and the
  plain release ships without it. See [GPU images](./hardware.md#gpu-images).
- Each `main` image also carries a `sha-<commit>` tag of the commit it was built from; a release is
  known by its version tag instead.

### Checking the signature

Once the repository is public, every published image is signed with
[cosign](https://docs.sigstore.dev/cosign/signing/overview/), without a key of ours: the signature
names the build that made it. Images published while the repository is private are not signed. To
check that a release's image was built by this repository's release workflow from a version tag:

```bash
cosign verify ghcr.io/homosanians/bullseye:0.1.0 \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com \
  --certificate-identity-regexp '^https://github\.com/Homosanians/bullseye/\.github/workflows/publish\.yml@refs/tags/v'
```

The command fails when the image was not signed or was signed by anything else. Images from `main`
are signed too, with `refs/heads/main` in place of the tag.

### Release files

Each release on GitHub carries these files beside its notes:

| File | What it is |
| --- | --- |
| `docker-compose.yml` | The compose file of that release |
| `env.example` | The settings template, with `BULLSEYE_VERSION` already set to that release; save it as `.env` beside the compose file (GitHub does not keep a leading dot in a file name) |
| `release.json` | What the release is, for tools: its version and channel (`stable`, or `staging` for a prerelease), the image and its digest, the database and recordings index versions, the versions of its internal interfaces, its compose contract, the oldest version that can update to it in one step, and whether it is breaking. `updaterDigest` is the updater image's digest, `null` in releases made before the updater existed; tools that read the file accept that |
| `install.sh` | The install script (see [Install with the script](./installation.md#install-with-the-script)). It installs that release's files; on a server that has Bullseye already, it changes nothing and says how to update |
| `SHA256SUMS` | The SHA-256 of each file above |
| `SHA256SUMS.sigstore.json` | The cosign signature of `SHA256SUMS`, made by the release workflow; on every release from 0.1.0 on (none before, while the repository was private). The install script refuses such a release without it. [Install with the script](./installation.md#install-with-the-script) has the command that checks it |

To check the files you downloaded, run this in their folder:

```bash
sha256sum --check --ignore-missing SHA256SUMS
```

## The version check

Bullseye asks GitHub now and then whether a newer release is out, and admins see the answer in
Settings. It is **on unless you turn it off**.

**What it sends.** Two plain HTTPS requests, about once a day:
1. `GET https://api.github.com/repos/Homosanians/bullseye/releases?per_page=30`, the list of releases;
2. when a newer release is on your channel, that release's `release.json` from its files on GitHub
   (see [Release files](#release-files)).

Each request carries exactly these headers, besides `Host`:
- `User-Agent: Bullseye/<version>`, the running version without its commit;
- `Accept: application/vnd.github+json, application/json`;
- `X-GitHub-Api-Version: 2022-11-28`.

Nothing else about the server is sent, not even the trace headers .NET would add: no site id, no address of yours beyond the one any connection shows, no
camera, no count of anything, no cookie and no token. Nothing is downloaded but those two files: the
check never pulls an image.

**When.** The first check comes at a random time within 6 hours of the start, so that servers do not
all ask at one hour; then once per `updates.check_interval`, a day by default (1 hour to 7 days).
**Check now** in Settings asks at once, at most once a minute.

**When it cannot tell.** A failed check is quiet: Settings says "Couldn't check for updates", and the
log says it once, as a warning, when checks start failing; never a banner or a health alert.
- GitHub unreachable, or an error on its side: it tries again after 1 hour, then 2, then 4, up to the
  interval.
- GitHub's limit for requests without an account (403 or 429): it tries again at the usual time.
- A release without a `release.json`, or a repository GitHub does not show (404 or 401): no
  information, not a failure.

A release found before stays offered through a failed check.

**Channels.** `updates.channel` is `stable` (releases only, the default) or `staging` (the builds of `main` too). A server
that chose `beta`, as version 0.1.0 called it, is on `staging`.
See [Channels and tags](#channels-and-tags).

**What it offers.** The newest release above the running one on your channel. Settings shows its
version and a link to its notes, and either **Update now**, when [the updater](#the-updater) is
running, or the lines to copy for [Update by hand](#update-by-hand). A release is never offered for
Update now, only by hand, when it is breaking, has another [compose contract](#the-compose-contract)
than yours, or needs an earlier release first (its `minUpgradeFrom`).

**Turning it off.** Set `updates.check` to off in Settings (or in the settings export). Then no request
leaves the server for updates, and Check now is refused. All three settings are the server's, not a
camera's.

**Development builds** (`0.0.0-dev`, `0.0.0-edge`, `0.0.0-lan`) are never offered a release: they are
updated by the deploy that built them. Settings says "Development build. Updates come from its own
deploy." and shows no button; Update now is refused by the API too.

**How the last update ended** is one of five: `updated`, `rolled-back` (the switch was undone),
`interrupted` (stopped before the switch, nothing changed; ask again), `failed` (left for you) or
`refused` (the updater or its update check turned it down before anything stopped; recording never
paused). Its reason never names a path.

**Update now** is for admins only. It writes one request for the updater (see
[Its files](#its-files)) and is recorded in Logs, Audit, with the admin who asked. It is refused
while a request waits or an update runs, and for any version but the one offered.

### In the app

Everything about updates is for admins; anyone else sees none of it, and their browser never asks.

- **The notice.** When a newer release is offered, a strip under the top bar says "Bullseye 0.2.0 is
  available.", with its release notes on GitHub and **Details**, which opens Settings, System,
  Updates. Hiding it hides that version only, for the admin who hid it, in that browser: another
  admin, even in the same browser, another browser, or the next release shows it again. It reads the server's answer when the page opens and then once
  an hour, so a release found by the daily check can take up to an hour to appear in an open page.
  It is not shown while Bullseye cannot be reached (that strip comes first), while an update runs,
  on a development build, or when the last check failed.
- **A failed update** (going back failed too) is said in the same strip first: "The update to
  Bullseye 0.2.0 failed.", with **Details**. Hiding it hides that attempt only, for that admin in that browser; another attempt that
  fails is said again.
- **Settings, System, Updates** shows the running version with its commit, the last check, and the
  newest release with a link to its notes. **Check now** asks at once. **Update now** asks first:
  recording pauses for the restart, tens of seconds, and longer if the new release must be rolled
  back. While the updater works the button stays busy; the page asks the server every 5 seconds and
  frees it when the update ends. The connection strip then says Bullseye was updated, with Reload.
- **By hand.** When the updater may not install the release, the card says why (a breaking release,
  another compose file, an earlier release needed first, or no updater running) and shows the lines
  of [Update by hand](#update-by-hand) to copy, or the pointer to the release's Upgrade notes.
- **How the last update ended** stays on the card until the next one:
  - *updated*: from which version to which;
  - *rolled back*: the update was undone, the earlier version is back, and the backup made before
    the update is kept (see [Rolling back](#rolling-back)), with the reason;
  - *interrupted*: it stopped before the switch and nothing changed; **Try again** asks for the same
    version;
  - *failed*: going back failed too, and the backup is kept for you;
  - *refused*: nothing stopped, so recording never paused, with the reason.
- **The version check's settings** are on the same card: Check for updates, the channel (Stable or
  Staging) and how often it asks. Under them, **Automatic updates**: Off, Notify or Install, and with
  Install, **Window starts at** and **Wait after a release** (see [Automatic updates](#automatic-updates)).
  Without the updater Install cannot be chosen, and the row says "Install needs the updater, which is
  not running."
- **Last automatic update** shows how the last update that automatic updates asked for ended, and
  when. How the last update ended starts with "Automatic update." when the schedule asked for it.
- **A development build** says "Development build. Updates come from its own deploy." and offers no
  button.
- **The System page** shows the running version in its Server card, for admins.

## The update check

Bullseye has an update check of its own, which a tool that updates it runs inside the container
before and after it changes the release. [The updater](#the-updater) runs it; you can run it by hand too.
It only reads: it changes no file, setting or database, and it stops nothing.

```bash
docker compose exec bullseye dotnet /app/control/Bullseye.Control.Host.dll --update-check <mode>
```

Each mode prints one line of JSON and ends with an exit code that says the outcome.

**Before an update:** `preflight <release.json>` reads the new release's `release.json` (see
[Release files](#release-files)), at a path inside the container such as `/updates`. It refuses an
update that would break the install, before anything stops, so recording never pauses for it. Each
reason has its own exit code:

| Exit | Reason | Refused when |
| --- | --- | --- |
| 0 | | Nothing is refused: the update may run |
| 3 | `schema` | The database is newer than the new release knows (`schemas.control`): it would refuse to start on it |
| 4 | `min-upgrade-from` | The running version is older than the new release's `minUpgradeFrom`: update to that one first |
| 5 | `compose` | The new release has another compose contract (`compose`) than the one this container was started with (see [The compose contract](#the-compose-contract)): follow its Upgrade notes by hand |
| 6 | `ai-contract` | A separate AI service (`BULLSEYE_AI_ADDRESS`) speaks another version of the internal interface than the new release (`contracts.aiHost`): update that AI service first. Also when it does not answer within 3 seconds, since its version cannot be told: check that it is reachable. It is asked even while no camera uses detection |
| 7 | `downgrade` | The new release is older than the running one: going back is done by hand (see [Going back to an earlier release](#going-back-to-an-earlier-release)) |
| 8 | `space` | The data volume has less free space than twice what the backup before the update copies: the `data` volume without `models/`, `backups/` and `run/` |

The AI service inside the image never refuses an update: it is replaced with the rest of the image.
Only an AI service on another machine is checked, as the server must keep working with it after the
update. Its address appears in the message.

When several hold, the line lists all of them, each with its exit code and a sentence that says
what to do, and the command exits with the lowest code. The same sentences go to standard error.

**Around the switch:** `snapshot` prints the running version and the cameras recording now. After
the new release starts, `verify <version> [<snapshot file>]` exits 0 only when all of these hold:
1. the running version is `<version>` (the commit after `+` does not count);
2. the control plane answers;
3. the recorder answers;
4. the recorder runs the database's configuration;
5. every camera in the snapshot records again.

Otherwise it exits 1, and its line names what did not hold: `version`, `control`, `media-core`,
`config`, or `camera:<id>`. A camera that did not record before the update does not count, nor does
one added since. Docker's own health is not enough for this: it stays healthy while the recorder is
away, on purpose (see [How the image runs](./installation.md#how-the-image-runs)).

In every mode, exit 1 also means the control plane did not answer, and 2 is a usage error, such as
a file that cannot be read.

**How it asks.** The check reads `GET /api/v1/health/update` on the loopback. That route answers
only a request from the loopback that carries a token the control plane writes at each start to
`/data/run/update-token`, which only Bullseye's own user may read. Anything else gets a 404,
because a reverse proxy on the same machine makes outside requests look like the loopback.


## The updater

The updater is a second, small container, `bullseye-updater`, that installs a new release for you:
it checks the release, backs up the data volume, switches, checks that Bullseye records again, and
rolls back on its own when it does not. It is **off unless you turn it on**, and nothing updates
without a request: an admin's **Update now** in Settings, System, Updates (see
[In the app](#in-the-app)), `POST /api/v1/updates/install`, or [automatic updates](#automatic-updates)
when an admin turned them on. Until asked, the updater only waits.

### Before you turn it on: the Docker socket

To start and stop containers the updater holds the Docker socket, `/var/run/docker.sock`. Access to
that socket is full control of Docker, which is full control of the server: OWASP's first Docker
rule is not to give it to a container at all
([Docker Security Cheat Sheet](https://cheatsheetseries.owasp.org/cheatsheets/Docker_Security_Cheat_Sheet.html)).
A read-only mount does not change that. So:

- **Bullseye itself never gets the socket.** It is the container the network reaches, and that does
  not change when you turn the updater on.
- **The updater is opt-in.** Without it you lose nothing but the button: the version check and the
  update by hand work the same.
- The updater listens on nothing and publishes no port. It drops every Linux capability but the
  three its backup needs (`CHOWN`, `DAC_OVERRIDE`, `FOWNER`), and gains no new privileges.
- It acts only on its own compose project (`bullseye`) and its own images
  (`ghcr.io/homosanians/bullseye` and `-updater`), each pulled by the digest that the release's
  signed `release.json` names. The only thing Bullseye can tell it is a version to install: its
  request is a file with an id, a version, who asked and when, and anything else is refused.

### Turning it on and off

- With the install script, answer yes to "Turn on the updater?", or pass `--updater yes`.
- By hand, add `COMPOSE_PROFILES=updater` to `.env` beside `docker-compose.yml`, then run
  `docker compose up --detach`. The updater's image is the release in `BULLSEYE_VERSION`, with the
  name `bullseye-updater`.

To turn it off, remove that line and run `docker compose stop bullseye-updater`, then
`docker compose rm bullseye-updater`. Its backups stay where they are.

`BULLSEYE_UPDATE_WAIT` in `.env` sets how many seconds a new release has to record again before
it is rolled back: 300 (the default) to 1800.

`BULLSEYE_UPDATE_KEEP` in `.env` sets how many of its backups the updater keeps: 3 (the default), 1
to 10; a number outside that is taken as the nearest end. See [Old backups](#old-backups).

### What it does

Each step is written to `updates/status.json` before it runs, and to a journal, so that an updater
stopped halfway (a power cut, `docker compose down`) finishes or rolls back when it starts again.

1. **Check the release.** It refuses a release older than the one running, itself, whatever the
   update check says: going back is done by hand. It downloads the release's `release.json`,
   `SHA256SUMS` and the signature of `SHA256SUMS`, with the same rules as the install script: every release from 0.1.0 on, its
   prereleases too, must be signed by this repository's release workflow. `release.json` must name
   Bullseye's own image. A breaking release is refused: update it by hand, following its Upgrade
   notes and [Update by hand](#update-by-hand).
2. **Ask the update check** (`--update-check preflight`, see [The update check](#the-update-check)).
   It refuses a release with another compose contract, a `minUpgradeFrom` above the running
   version, a database newer than the release knows, an older release, a separate AI service that
   must be updated first, and a data volume with less free space than twice the backup.
3. **Check the images.** It verifies the signatures of Bullseye's new image and of the updater's,
   pulls both by digest and checks that each is the release's digest.
4. **Note what records** (`--update-check snapshot`): the cameras recording now. It also checks
   that the `data` volume it backs up is the one Bullseye runs on, by the token Bullseye writes there
   at each start, and refuses otherwise.
5. **Stop** Bullseye, with its 30 seconds to close the recordings' segments.
6. **Back up** the `data` volume, without `models/`, `backups/` and `run/`, to
   `/data/backups/update-<from>-to-<to>-<id>/`, with a `manifest.json` that lists every file with
   its size, SHA-256, owner and mode. The recordings are not copied.
7. **Switch.** In `.env` it sets `BULLSEYE_VERSION` to the new release and keeps the earlier line as
   a comment, then starts Bullseye.
8. **Check again** (`--update-check verify`), every 10 seconds for up to `BULLSEYE_UPDATE_WAIT`.
   Docker's own health is not enough: it stays healthy while the recorder is away, on purpose.
9. **Pass:** the state is `done`. It removes the earlier release's image when no other tag names it
   (by its tag and digest, never a prune), removes [old backups](#old-backups) beyond the ones it
   keeps, then replaces itself with the new release's updater.

Nothing has stopped before step 5, so a refusal or a failed check there never pauses recording.

**Interrupted.** When an update stops before the switch (the updater was restarted, or the stop or
the backup failed), the earlier release starts again and must pass its check; the state is then
`interrupted`. Nothing changed: the version is not a bad one, and you may ask for it again. If the
earlier release does not pass its check, the state is `failed`.

### Rolling back

When the check in step 8 fails, the updater rolls back on its own:

1. It stops Bullseye.
2. It checks the backup against its manifest, then copies it back over the `data` volume, with each
   file's owner and mode. A `-wal` or `-shm` file beside a restored database that the backup does
   not have is removed: SQLite would otherwise replay the newer release's changes onto the restored
   file.
3. If the newer release has another recordings index version (`schemas.index` in `release.json`),
   it moves `index.sqlite` aside to `index.sqlite.from-<to>-<id>`, so that the earlier release makes
   the index again from the recordings.
4. It sets `BULLSEYE_VERSION` back, starts Bullseye, and checks again.

The state is then `rolled-back`, with the reason. If the earlier release fails its check too, the
state is `failed` and the updater touches nothing more: the backup is still there for you.

**What a rollback loses:** every change the newer release made to the database before the rollback,
which is minutes of running: events, settings and users. **What it keeps:** the recordings, whose
files stay; with an index rebuilt, playback of older footage is incomplete until the rebuild ends,
as it reads the whole recordings volume.

**Recording stops** for the stop and the start, tens of seconds. When the check fails, it stops for
up to `BULLSEYE_UPDATE_WAIT` more, plus the rollback. This is why an update runs when an admin asks
or in the schedule's window, never as soon as a release is out.

### Its files

The `updates` volume holds what Bullseye and the updater share:

| File | Written by | What it is |
| --- | --- | --- |
| `request.json` | Bullseye | A request: `{"id", "target", "requestedBy", "at"}`. Each id is handled once. The updater takes the file away as it reads it: one plain file of at most 1024 bytes, or it is refused. Bullseye writes it whole (under another name first, then renamed) and never over a request still waiting. `requestedBy` is `schedule`, or the admin's user id, 32 lower-case hex digits; anything else is refused. Logs, Audit names the admin |
| `status.json` | the updater | The request in hand: `{id, state, step, from, to, error, requestedBy, at}`. `state` is `resolving`, `verifying`, `stopping`, `backing-up`, `switching`, `gating`, `rolling-back`, or how it ended: `done`, `interrupted` (stopped before the switch, nothing changed; ask again), `rolled-back` (the switch was undone), `failed` or `refused` |
| `updater.json` | the updater | `{version, at}`, every 10 seconds while it runs. Bullseye takes the updater for absent when this is older than a minute, except while an update is in hand: a long backup writes none |
| `history` | the updater | How each update ended, one line each, the newest last: the newest 100 or so, and every `rolled-back` and `failed` line, which are never dropped: `{"id", "state", "from", "to", "requestedBy", "at"}`. Bullseye reads it for the last automatic attempt and for the versions rolled back here |
| `backups.ledger` | the updater | The backups it made, one line each: `<id> <from> <to> kept`, `held` for the backup of an update that ended `interrupted` or `failed`, or `pruning` while one is removed. Only a backup named here is ever removed (see [Old backups](#old-backups)) |
| `journal.json`, `handled`, `release-<id>.json`, `snapshot-<id>.json` | the updater | Its own: where an update stands, the ids handled, and what the update check read |

The updater makes the volume's folder its own, writable by Bullseye's group and sticky, so that
Bullseye can add a request but never change or remove a file the updater wrote. It reads its
`journal.json`, `history` and `backups.ledger` only when they are plain files it owns, so a file
Bullseye put there first is never acted on.

### Old backups

Each update makes a backup in `/data/backups` (step 6). The updater removes old ones itself, and only
after an update passes (`done`): a rollback, a refusal, an interrupted or a failed update keeps every
backup.

- **What goes:** the backups it made beyond the newest `BULLSEYE_UPDATE_KEEP` (3 by default, 1 to 10),
  oldest first.
- **What never goes, whatever its age:**
  - the newest backup;
  - a backup made from the version that runs now, or from the version before it;
  - the backup of an update that ended `interrupted` or `failed`: it is `held` in `backups.ledger` itself, so no number of later updates or refusals lets it go (remove it by hand when you no longer need it);
  - a backup not listed in `backups.ledger`, among them every backup made before this version of the
    updater: remove those by hand when you no longer need them;
  - a listed backup whose folder is a link, is not the updater's, or has no `manifest.json` naming that
    backup's id and versions (it is left alone and dropped from the list);
  - anything else in `/data/backups`, such as a copy of your own, and anything outside it.
- **How:** the updater marks the backup in `backups.ledger`, renames its folder to
  `.pruning-<id>` beside it, removes that, then drops the line. It works inside `/data/backups` by
  the folder's own name and follows no link. An updater stopped halfway finishes the removal when it
  starts again, from the mark; a removal not yet begun is first checked against the rules above
  again, and the backup is kept if one of them holds now. Running it again removes nothing more.
- **Who decides:** only the updater, which holds the backups (Bullseye cannot even read them).
  Bullseye has no way to name a backup or a path to remove: a request is a version and nothing else.

## Automatic updates

Settings, System, Updates, **Automatic updates** (`updates.auto`) says what Bullseye does about a new
release. Like every `updates.*` setting it is the server's, not a camera's.
- **Notify** (the default): admins are told in the strip under the top bar, as
  [In the app](#in-the-app) says. Nothing is installed.
- **Install**: the same, and Bullseye installs the release by itself, at night, through
  [the updater](#the-updater), as below.
- **Off**: the strip says nothing of a new release (Settings still shows it, and a failed update is
  still said). Nothing is installed.

A value saved while this setting was on/off is read as Install (on) or Off (off).

**How long it waits.** A release is installed only once it has been out **Wait after a release**
(`updates.min_age_days`) days, 3 by default, 0 to 30, counted from the `published` time in its
`release.json`. A release without one is never installed automatically. **Update now** never waits.
On the Staging channel nothing waits, and the setting is not shown: only the newest build is offered,
and it would seldom be days old.

**When.** In a window of one hour that starts at **Window starts at** (`updates.window`, 03:00 by
default), on the server's clock (`time.zone`). Bullseye looks every 5 minutes and asks at most once in
each window, even when an update restarts it inside the window.
- On the night the clocks go forward, a start the clock skips (02:30 when 02:00 jumps to 03:00) opens
  the window at the jump, for an hour.
- On the night the clocks go back, a start the clock passes twice opens the window the first time,
  for one hour of real time: one window that night.

**What it installs.** Exactly what **Update now** could install, and less:
- only the release the version check offers, so only with Check for updates on;
- only on your channel: a staging build only on Staging;
- only one click could install: the same compose contract, not breaking, no earlier release needed
  first, and the updater running;
- never a version an update rolled back on this server, whoever asked for that update. The next newer
  version is tried. A version whose update was `interrupted` changed nothing, so it is tried again;
- never on a development build.

**When it waits.** It asks only while the updater is idle: never while a request waits or an update
runs, never without the updater, and never while the last update is left `failed` for you. Once an
admin has dealt with that and an update ends otherwise, it goes on.

**How it asks.** It writes the same request as Update now, with `"requestedBy": "schedule"`; the
updater checks everything again (the signatures, the update check), and itself refuses a request from
the schedule for a version it rolled back. Each request is in Logs, Audit, as the server, named
"Automatic updates". Each update that ends is said once in the server's log (`docker compose logs
bullseye`), with who asked: a pass as information, anything else as a warning. The card shows the last automatic attempt; a failed update
is also said in the strip under the top bar, as any failed update is.

**Admins are told.** Each update automatic updates asked for that was installed, rolled back or
failed is an event in Events (about no camera, so admins alone see it) and a notification,
**Automatic update ended**, through the usual paths: push and e-mail for admins by default, a row of
their notification settings they may turn off; nobody else has the row. It names the versions and
nothing about anyone, and is in Logs, Audit, as the server, named "Automatic updates". Each update
is told once, however often Bullseye restarts. An update that was interrupted or refused changed
nothing and is not told; an update an admin asked for is on the card where they asked.

## Backups

**Made for you.** When a release changes a database's layout, the control plane first copies the
database whole, then changes it. Both databases in the `data` volume are copied this way: the
settings database (`control.sqlite`) and the event and audit logs, with the faces Bullseye has seen
(`logs.sqlite`):
- the copy goes to the `data` volume as `control.sqlite.v<N>.bak` or `logs.sqlite.v<N>.bak`, where
  `<N>` is the layout's version before the update;
- the change is all or nothing: a failed update leaves the database as it was, and keeps the copy;
- of the `logs.sqlite` copies, the two newest stay and older ones are deleted after an update that
  worked. Nothing else in the volume is deleted with them;
- `logs.sqlite` is copied only when the volume has twice its size free. Without that room, or when
  its update fails, Bullseye keeps it as it is and runs without the logs until it is fixed (see
  [the event log](./logs.md#how-long-they-are-kept)).

No copy is made when the layout did not change. The recordings are never copied: an update does not
touch the footage.

**By hand.** The `data` volume holds the database, the settings and the keys. It is small: copy it
whole before an update you are unsure of. With the container stopped, so that the copy is
consistent:

```bash
docker compose stop bullseye
docker cp "$(docker compose ps --all --quiet bullseye)":/data ./bullseye-data-backup
docker compose start bullseye
```

Recording stops while the container is stopped.

## Going back to an earlier release

**Change `BULLSEYE_VERSION` back only if the update did not change the database.** A release
refuses a database that a newer release changed, rather than guess at it, and says so in its log.
In that case the way back is the copy made before the change:

1. Find the copy to use. `<N>` is the earlier release's database version: `schemas.control` in
   that release's `release.json`. Going back from 0.3 to 0.2 needs 0.2's number, not the newest
   copy. To list the copies there are:

   ```bash
   docker compose run --rm --no-deps --entrypoint sh bullseye -c 'ls -l /data/control.sqlite*'
   ```

2. Run `docker compose stop bullseye`.
3. Move the newer database aside, with its log files, and put the copy in its place. Replace `<N>`
   with the number from step 1:

   ```bash
   docker compose run --rm --no-deps --entrypoint sh bullseye -c '
     cd /data && mkdir -p newer &&
     for f in control.sqlite control.sqlite-wal control.sqlite-shm; do [ ! -e "$f" ] || mv "$f" newer/; done &&
     cp -p control.sqlite.v<N>.bak control.sqlite'
   ```

   This runs as Bullseye's own user, so the files keep their owner. The newer database stays in
   `/data/newer` until you delete it.

   Do the same for `logs.sqlite` when the update made a `logs.sqlite.v<M>.bak`: the copy whose time
   (`ls -l /data/logs.sqlite*`) is the update's. Without it the earlier release refuses the newer
   `logs.sqlite`, keeps it as it is, and runs without events and faces; System, Health then names
   the version it knows. Replace `<M>` with that copy's number:

   ```bash
   docker compose run --rm --no-deps --entrypoint sh bullseye -c '
     cd /data && mkdir -p newer &&
     for f in logs.sqlite logs.sqlite-wal logs.sqlite-shm; do [ ! -e "$f" ] || mv "$f" newer/; done &&
     cp -p logs.sqlite.v<M>.bak logs.sqlite'
   ```
4. Set `BULLSEYE_VERSION` back to the earlier release, then run `docker compose up --detach`.

Everything changed since the update is lost: cameras, settings, users and events. The footage
stays.

Two messages may follow. Both are expected after going back:
- **The recordings index.** If the newer release changed the index on the recordings volume
  (`index.sqlite`), the earlier release refuses it and says so in its log. Stop the container and
  move that file aside. The index is then made again from the recordings at the next start.
- **The recorder's settings.** The recorder may still run the newer release's cameras and settings.
  If applying the restored database's would stop cameras that record now, Bullseye waits for an
  admin to confirm. See [Troubleshooting](./installation.md#troubleshooting), under "The recorder
  runs a configuration this database does not know".
