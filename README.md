<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="design-system/brand/logo-dark.svg">
    <img src="design-system/brand/logo.svg" alt="Bullseye" width="300">
  </picture>
</p>

# Bullseye

**A self-hosted network video recorder for ONVIF and RTSP cameras of any vendor.**

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/public/img/screenshots/live-dark.png">
  <img src="docs/public/img/screenshots/live-light.png" alt="Live: seven cameras in the grid, with the timeline of today's detections">
</picture>

Bullseye records your cameras on your own server and plays them back in the browser, on a computer or
a phone. Recording is planned to need no more than a small Intel mini PC with 4 GB of memory, because
it never decodes the video. Object detection is built in. Licence plates, face recognition and smart
search are modules, which you switch on in the same image when the hardware can carry them.

> **Pre-release.** There is no stable version yet. Settings, the API and stored data can still change
> between versions, Bullseye has had no independent security review, and it has run on few camera
> models. Do not rely on it as your only recorder, and do not expose it directly to the internet.

## Features

### Recording

- Records each camera's main and sub streams as standard fragmented MP4 files: no private container
  format, and any player that knows the codec opens them. The video is copied as the camera sends it,
  never decoded or re-encoded.
- Records always, on events only, or not at all, for all cameras or for one camera.
- Removes old footage by age, by space, or automatically by space with an age limit; event footage
  can be kept longer.
- Watches every stream and tells you when a camera stops recording what it should.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/public/img/screenshots/storage-dark.png">
  <img src="docs/public/img/screenshots/storage-light.png" alt="Settings, Storage and Retention: the space used by quality and the space limit">
</picture>
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/public/img/screenshots/camera-settings-dark.png">
  <img src="docs/public/img/screenshots/camera-settings-light.png" alt="One camera's settings beside its live picture: retention and recording">
</picture>

### Live and playback

- Live grid and one-camera view, a timeline with the events on it, and scrubbing through recordings.
- Camera sound in live view and in playback, and **Hold to talk** through the camera's speaker where
  the camera supports it.
- Pan, tilt and zoom controls, presets and click to move, and autotrack that follows a person or a
  vehicle.

### Events and filters

- The cameras' own ONVIF events, and object detection on the server for people, vehicles and animals,
  with zones and motion masks.
- One kind of filter decides what the events feed, search and notifications show.
- **Home** and **Away** modes, switched by hand or on a weekly schedule; a filter can check the mode,
  and automatic autotrack can differ between them.
- Push notifications to browsers and phones, and e-mail, chosen by each user.
- **Cases**: clips about one incident collected with notes, downloaded as one file or shared by link.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/public/img/screenshots/camera-dark.png">
  <img src="docs/public/img/screenshots/camera-light.png" alt="One camera large, with the timeline and its detections">
</picture>
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/public/img/screenshots/events-dark.png">
  <img src="docs/public/img/screenshots/events-light.png" alt="Events: detections of people, vehicles and animals, with one playing">
</picture>

### Smart search

- Find people and vehicles by their colours and the way they went, or by a sentence such as "a man in a
  red jacket at the gate yesterday".
- Find whole scenes too, such as a gate left open or a car parked for the night.
- Sentences are read in English and Russian.

<!-- screenshot: 5 -->

### Faces and plates

- **Face recognition**: name the people your cameras see, keep lists, and be told when someone on a
  list is seen.
- **Licence plates**: plates read from the recording, listed with their crop, camera and time.

### Phone

- The web app works in a phone's browser: Live, playback, events and settings.
- Push notifications reach a phone once it trusts the server's certificate; Bullseye makes its own
  certificate authority for that.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/public/img/screenshots/phone-live-dark.png">
  <img src="docs/public/img/screenshots/phone-live-light.png" alt="Live on a phone" width="300">
</picture>
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/public/img/screenshots/phone-events-dark.png">
  <img src="docs/public/img/screenshots/phone-events-light.png" alt="Events on a phone" width="300">
</picture>

### Privacy and access

- No cloud account. Recordings, events and faces are kept on your server.
- Privacy masks black out part of a picture wherever it is shown.
- Users with levels, permissions and camera scopes, and an audit log of what each one changed.
- The daily check for new releases sends no site id and nothing about your server beyond the running
  version, and can be turned off.

<!-- screenshot: 10 -->

## Quick start

You need a Linux server with Docker, Compose 2.17 or newer, and
[cosign](https://docs.sigstore.dev/cosign/system_config/installation/), which checks the signature of
every signed release. The install script checks the server, downloads the release's files, checks
their signature and starts Bullseye:

```bash
curl -fsSL https://github.com/Homosanians/bullseye/releases/latest/download/install.sh | sudo bash
```

Or with Compose yourself:

```bash
mkdir bullseye && cd bullseye
curl -fsSLO https://github.com/Homosanians/bullseye/releases/latest/download/docker-compose.yml
curl -fsSL -o .env https://github.com/Homosanians/bullseye/releases/latest/download/env.example
nano .env    # optional: BULLSEYE_ADMIN_PASSWORD; empty, the first page asks for a setup code
docker compose up --detach
docker compose logs bullseye | grep "setup code"
```

Then open `https://<server address>/`, for example `https://192.0.2.10/`, and add your cameras under
**Devices › Add camera**.

These lines need the first public release of Bullseye: until it is out, `releases/latest` has no
install files and they fail. [Installation](https://homosanians.github.io/bullseye/installation/) says how to
install a beta, how to read the script before you run it, and what every setting does. Other ways to
install, Proxmox among them, are on [Install methods](https://homosanians.github.io/bullseye/install-methods/).

## Updating

Bullseye runs the release named in `.env` (`BULLSEYE_VERSION`) and changes it only when you do or
when an admin chooses to.

- **By hand:** set the new `BULLSEYE_VERSION` in `.env`, then `docker compose pull` and
  `docker compose up --detach`.
- **One click:** the updater, a small second container you turn on yourself, installs a release when
  an admin presses **Update now** in Settings, System, Updates. It backs up the data first, checks that
  Bullseye records again, and rolls back on its own when it does not. It holds the Docker socket, so it
  is off unless you turn it on; Bullseye itself never gets the socket.
- **Automatic updates:** **Off**, **Notify** (the default: admins see a new release, nothing is
  installed) or **Install** (the updater installs it at night, once it has been out 3 days; you can change this).
  A release that needs steps by hand is never installed by itself.

[Updating](https://homosanians.github.io/bullseye/updating/) explains each, and what the daily version
check sends.

<!-- screenshot: 12 -->

## Hardware

> **Planned targets, not measurements.** None of this has been benchmarked. Camera counts and frame
> rates per tier are unknown until they are measured.

One image for every machine; features switch on according to what the hardware can carry. Each tier
adds to the one before it.

| Tier | Hardware | What it is planned to add |
| --- | --- | --- |
| Recorder | An Intel mini PC (NUC class) with 4 GB of memory | Recording, live view, playback, the cameras' own events, alerts, search by filters |
| Analysis | 8 GB of memory or more with an Intel GPU, or a separate machine | Motion and object detection on the server, face recognition, licence plates, smart search by colour, direction and sentence |
| Search | A dedicated GPU, in the same machine or a separate one | Search across cameras by similarity and by photo |

Today the image is built for x86-64 and 64-bit ARM Linux; the ARM image is built and started under
emulation, but not yet tested on ARM hardware. Detection runs on the CPU; images that use an Intel or NVIDIA
GPU come later. See [Hardware](https://homosanians.github.io/bullseye/hardware/).

## Documentation

The documentation is at [homosanians.github.io/bullseye](https://homosanians.github.io/bullseye/):

- [Installation](https://homosanians.github.io/bullseye/installation/) and
  [Install methods](https://homosanians.github.io/bullseye/install-methods/)
- [Proxmox](https://homosanians.github.io/bullseye/proxmox/)
- [Updating](https://homosanians.github.io/bullseye/updating/)
- [Hardware](https://homosanians.github.io/bullseye/hardware/)
- [Cameras](https://homosanians.github.io/bullseye/cameras/)
- [Recording and storage](https://homosanians.github.io/bullseye/recording/)
- [Troubleshooting](https://homosanians.github.io/bullseye/troubleshooting/common-problems/)

Its source is in `docs/`.

## Project status

Bullseye is pre-1.0. Not there yet:

- images that use a GPU;
- analysis and search on a separate machine (today a tier is one machine);
- testing on many camera models and on ARM hardware.

The [Roadmap](https://homosanians.github.io/bullseye/roadmap/) gives the order of the planned work.

## Build from source

The server is C# on .NET 10 (the SDK named in `global.json`); the web app is React and TypeScript on
Node 24.

```bash
dotnet build Bullseye.slnx
dotnet test Bullseye.slnx
```

The component tests record from `tools/CameraSim`, which needs Docker; without it they skip
themselves.

In `web/`: `npm ci`, `npm run lint`, `npm test`, `npm run build`.
`web/README.md` lists the other commands, among them the dev server and the browser tests.

| Folder | What |
| --- | --- |
| `src/` | The server: the recorder (media host), the control plane and the AI host |
| `web/` | The web app |
| `tests/` | Unit and component tests |
| `tools/` | `CameraSim` (simulated cameras), `GapCheck` (checks recordings for gaps), `CameraProbe` (reads what ONVIF cameras offer), model export and measuring tools |
| `design-system/` | Design tokens, rules and a specimen page |
| `locales/` | Translation catalogues |
| `deploy/` | The container files, the install script, the updater and the licence records of the AI models |
| `docs/` | The documentation site |

## Community

- Bugs and ideas: open an issue. For anything larger than a small fix, open an issue before a pull
  request. [CONTRIBUTING.md](CONTRIBUTING.md) says what to include and how to build and test.
- Report a vulnerability privately, through GitHub's private vulnerability reporting: the
  repository's **Security** tab, **Report a vulnerability**. Never in a public issue. See [SECURITY.md](SECURITY.md).

## Licence

Bullseye is under the GNU Affero General Public License, version 3 or later: see [LICENSE](LICENSE). The third-party
components in the image keep their own licences; their texts are in `/app/licenses` inside the image.
