<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="design-system/brand/logo-dark.svg">
    <img src="design-system/brand/logo.svg" alt="Bullseye" width="300">
  </picture>
</p>

<p align="center">
  <strong>A self-hosted video recorder for ONVIF and RTSP cameras of any vendor.</strong><br>
  Your cameras, recorded on your own server, watched in the browser. No cloud account.
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/licence-AGPL--3.0--or--later-blue" alt="Licence: AGPL-3.0-or-later"></a>
</p>

<p align="center">
  <a href="https://homosanians.github.io/bullseye/">Documentation</a>&nbsp;&nbsp;|&nbsp;&nbsp;
  <a href="#quick-start">Quick start</a>&nbsp;&nbsp;|&nbsp;&nbsp;
  <a href="https://homosanians.github.io/bullseye/hardware/">Hardware</a>&nbsp;&nbsp;|&nbsp;&nbsp;
  <a href="https://homosanians.github.io/bullseye/roadmap/">Roadmap</a>
</p>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/public/img/screenshots/live-dark.png">
  <img src="docs/public/img/screenshots/live-light.png" alt="Bullseye in the browser: Live, nine cameras in a grid beside the timeline of today's detections">
</picture>

> **Pre-release.** Bullseye has no stable version yet. Settings, the API and stored data can still
> change between versions, it has had no independent security review, and it has run on few camera
> models. Do not rely on it as your only recorder, and do not expose it directly to the internet.

## What it does

- **Records** each camera's main and sub streams as standard MP4 files, always, on events only, or
  not at all. The video is copied as the camera sends it, never decoded or re-encoded, and any
  player that knows the codec opens the files.
- **Keeps what matters** and removes the rest after a fixed number of days, or by space with an
  optional age limit; event footage can be kept longer. Every stream is watched, and Bullseye tells you when a camera stops recording.
- **Detects** people, vehicles and animals on the server, with zones and masks, beside the cameras'
  own ONVIF events.
- **Recognises faces and licence plates** as optional modules: off until you switch them on, and
  their models are downloaded only after an admin has seen how much that is.
- **Finds footage by a sentence**, such as "a man in a red jacket at the gate yesterday", with the
  smart search module. Sentences are read in English and Russian.
- **Notifies you** by push to browsers and phones, and by e-mail, chosen by each user, with quiet
  hours. **Home** and **Away** modes change nothing by themselves; a filter can check the mode.
- **Works on a phone** in its browser: live view, playback, events and settings. There is no app to
  install.
- **Grows with modules**: each one switched on in Settings, on all cameras or some, and only where
  the hardware can carry it.

## Quick start

You need a Linux server with Docker and Compose 2.17 or newer. The install script also needs
[cosign](https://docs.sigstore.dev/cosign/system_config/installation/), with which it checks the
signature of each release. It checks the server, downloads the release's files, verifies them and
starts Bullseye:

```bash
curl -fsSL https://github.com/Homosanians/bullseye/releases/latest/download/install.sh | sudo bash
```

Or with Compose yourself. This path does not check any signature; [Checking the
signature](https://homosanians.github.io/bullseye/updating/#checking-the-signature) shows how to do
it by hand.

```bash
mkdir bullseye && cd bullseye
curl -fsSLO https://github.com/Homosanians/bullseye/releases/latest/download/docker-compose.yml
curl -fsSL -o .env https://github.com/Homosanians/bullseye/releases/latest/download/env.example
nano .env    # optional: BULLSEYE_ADMIN_PASSWORD; left empty, the first page asks for a setup code
docker compose up --detach
docker compose logs bullseye | grep "setup code"
```

Then open `https://<server address>/`, for example `https://192.0.2.10/`, and add your cameras
under **Devices › Add camera**.

> These lines work from the first public release on. Until it is out, `releases/latest` has no
> install files. [Installation](https://homosanians.github.io/bullseye/installation/) explains how
> to install a staging build, how to read the script before you run it, and every setting.
> [Install methods](https://homosanians.github.io/bullseye/install-methods/) covers Proxmox and the
> methods that are planned.

## Hardware at a glance

| You want | You need |
| --- | --- |
| Recording only: live view, playback, the cameras' own events | A small Intel mini PC with 4 GB of memory |
| Detection, faces, plates and smart search | 8 GB of memory or more; an Intel or NVIDIA GPU with the `-openvino` or `-cuda` image (a separate machine is planned) |

These are planned targets, not measurements: nothing has been benchmarked yet. Today detection and
the modules run on the CPU in the plain image, and on an Intel or NVIDIA GPU in the `-openvino` and
`-cuda` images (x86-64; not yet measured on real GPUs). The plain image is built
for x86-64 and 64-bit ARM Linux. Each release's ARM image is checked to start and answer its health
check on an ARM machine; no end-to-end test runs on ARM, and it has not been tested on ARM servers.
See
[Hardware](https://homosanians.github.io/bullseye/hardware/).

## Documentation

The documentation is at [homosanians.github.io/bullseye](https://homosanians.github.io/bullseye/),
and its source is in [`docs/`](docs/src/content/docs/).

- Getting started: [Installation](https://homosanians.github.io/bullseye/installation/),
  [Install methods](https://homosanians.github.io/bullseye/install-methods/),
  [Proxmox](https://homosanians.github.io/bullseye/proxmox/),
  [Updating](https://homosanians.github.io/bullseye/updating/)
- Cameras and recording: [Cameras](https://homosanians.github.io/bullseye/cameras/),
  [Recording and storage](https://homosanians.github.io/bullseye/recording/),
  [Detection](https://homosanians.github.io/bullseye/detection/),
  [Notifications](https://homosanians.github.io/bullseye/notifications/)
- Modules: [Modules](https://homosanians.github.io/bullseye/modules/),
  [Face recognition](https://homosanians.github.io/bullseye/faces/),
  [Licence plates](https://homosanians.github.io/bullseye/plates/),
  [Smart search](https://homosanians.github.io/bullseye/smart-search/)
- When something is wrong:
  [Troubleshooting](https://homosanians.github.io/bullseye/troubleshooting/common-problems/)

## Status

Bullseye is pre-1.0 and has one maintainer. It records, plays back, detects and notifies today;
the [Introduction](https://homosanians.github.io/bullseye/) lists what works and what does not.
Not there yet:

- GPU images measured on real hardware (they are built and fall back to the CPU, but are not
  benchmarked);
- analysis and search on a separate machine (planned; today everything runs on one machine);
- measured hardware tiers, and testing on many camera models and on ARM hardware.

The [Roadmap](https://homosanians.github.io/bullseye/roadmap/) gives the order of the planned work.
Bug reports from real cameras help most.

---

## In more depth

### Recording

- Each camera's main and sub streams are written as fragmented MP4 files: no private container
  format. Recording never decodes video, which is why a small machine can record.
- Retention removes footage after a fixed number of days, or automatically by space with an
  optional age limit. The strategy is chosen for the whole server; the days, the age limit and how
  long event footage is kept can be set for all cameras or per camera. A reserve of the disk is
  always kept free.
- Recording comes first: under load, analysis gives way. It runs at a lower priority, and it is
  the first process stopped when memory runs out. Live view keeps every frame, even when a slow
  disk makes the recorder drop some.

### Live view and playback

- A live grid and a one-camera view, a timeline with the events on it, and scrubbing through
  recordings.
- Camera sound in live view and playback, and **Hold to talk** through the camera's speaker where
  the camera supports it.
- Pan, tilt and zoom with presets and click to move, and autotrack that follows a person or a
  vehicle.
- H.265 plays where the browser can decode it; transcoding for other devices is planned.

### Events, filters and notifications

- One kind of filter decides what the events feed, search and notifications show.
- **Home** and **Away** modes, switched by hand or on a weekly schedule; a filter can check the mode.
- Push to browsers and phones (once the device trusts the server's own certificate authority) and
  e-mail. Webhooks, MQTT and other channels are planned.
- **Cases** collect clips about one incident with notes, downloaded as one file or shared by link.

### Privacy and access

- No cloud account. Recordings, events and faces stay on your server.
- Privacy masks black out part of a picture wherever it is shown.
- Users with levels, permissions and camera scopes, and an audit log of what each one changed.
- The check for new releases, daily by default, sends nothing about your server beyond the running
  version, and can be turned off.

### Updating

Bullseye runs the release named in `.env` (`BULLSEYE_VERSION`) and changes it only when you do, or
when an admin chooses to.

- **By hand:** set the new `BULLSEYE_VERSION` in `.env`, then run `docker compose pull` and
  `docker compose up --detach`.
- **One click:** the updater, a small second container that is off unless you turn it on, installs
  a release when an admin presses **Update now**. It backs up the data first, checks that Bullseye
  records again, and rolls back when it does not. It holds the Docker socket; Bullseye itself never
  does.
- **Automatic:** **Off**, **Notify** (the default: admins are told, nothing is installed) or
  **Install** (the updater installs a release at night, once it has been out 3 days, both by
  default). A release
  that needs steps by hand is never installed by itself.

Images are published to `ghcr.io/homosanians/bullseye` for `linux/amd64` and `linux/arm64`.
Every release from 0.1.0, the first public one, on is signed with cosign. [Updating](https://homosanians.github.io/bullseye/updating/) lists
the tags, the channels and what the version check sends.

### Build from source

The server is C# on .NET 10 (the SDK named in `global.json`); the web app is React and TypeScript
on Node 24.

```bash
dotnet build Bullseye.slnx
dotnet test Bullseye.slnx --filter "Category!=Measurement"
```

In `web/`: `npm ci`, then `npm run dev` for the app with a mocked API, or `npm run lint`,
`npm test` and `npm run build`. [CONTRIBUTING.md](CONTRIBUTING.md) has the full set-up, the
simulated cameras and the end-to-end test.

| Folder | What |
| --- | --- |
| `src/` | The server: the recorder (media host), the control plane and the AI host |
| `web/` | The web app |
| `tests/` | Unit, component and end-to-end tests, and their fixtures |
| `tools/` | Simulated cameras, a recording gap checker, an ONVIF probe, a talk probe, model export, plate fixtures, measuring tools, and the CI and review gate scripts |
| `design-system/` | Design tokens, rules and a specimen page |
| `locales/` | Translation catalogues |
| `deploy/` | The compose files, the install script, the updater, and the licence records of the AI models |
| `docs/` | The documentation site |

## Contributing

Questions and ideas go to [Discussions](https://github.com/Homosanians/bullseye/discussions); bug
reports and camera reports are issues. A pull request starts from an issue or a discussion where a
maintainer agreed on the change: one without may be closed without a review. [CONTRIBUTING.md](CONTRIBUTING.md)
says what to include in a report, how to build and test, and what a pull request must follow.

## Security

Report a vulnerability privately, through GitHub's private vulnerability reporting: the
repository's **Security** tab, **Report a vulnerability**. Never in a public issue. See
[SECURITY.md](SECURITY.md).

## Licence

Bullseye is under the GNU Affero General Public License, version 3 or later: see
[LICENSE](LICENSE). The third-party components in the image keep their own licences.
`/app/licenses` inside the image holds the licences of FFmpeg (with the notices of the libraries it
bundles), ONNX Runtime (with its third-party notices) and FFmpeg.AutoGen, and the built-in AI
model's licence, card and source; the licences of the other packages are not collected there yet.
The AI models' licence records are in `deploy/licenses`.
