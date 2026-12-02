---
title: Introduction
---

Bullseye is a self-hosted network video recorder (NVR) for ONVIF and RTSP cameras of any vendor. It
records your cameras on your own server and plays them back in the browser, on a computer or a phone.
Recording is planned to need no more than a small Intel mini PC with 4 GB of memory, because it never
decodes the video. Object detection is built in; licence plates, face recognition and smart search
are modules you switch on, in the same image, when the hardware can carry them.

:::caution[Pre-release]

Bullseye is pre-release software, not yet relied on to guard anything. There is no stable version
yet: settings, the API and stored data can still change between versions. It has had no independent
security review and has run on few camera models. Do not rely on it as your only recorder, and do
not expose it directly to the internet.

:::

## What works today

- **One container image** with the recorder, the control plane, the AI host and the web app. See
  [Installation](./installation.md), [Install methods](./install-methods.md) and
  [Updating](./updating.md).
- **Cameras added in the web app.** The adoption wizard finds ONVIF cameras, logs in and reads their
  streams; a camera can also be added by its address. See [Cameras](./cameras/index.md).
- **Recording** of each camera's main and sub streams to standard fragmented MP4 files, always, on
  events only, or not at all. See [Recording and storage](./recording/index.md).
- **Retention** by age, by space, or automatically by space with an age limit, with event footage
  kept longer. See [How old footage is removed](./recording/index.md#how-old-footage-is-removed).
- **Live view and playback** in the browser: the live grid, one camera with its timeline and
  events, and the camera's [sound](./sound.md), with talk-back where the camera supports it.
- **Events** from the cameras themselves and from [object detection](./detection.md) on the server,
  with [zones and masks](./zones.md), in the [event log](./logs.md).
- **Filters, notifications and modes:** push and e-mail [notifications](./notifications.md) chosen
  by each user, and [Home and Away](./modes.md) modes.
- **PTZ** controls, presets and click to move, and [autotrack](./autotrack.md). See [PTZ](./ptz.md).
- **Modules** for [licence plates](./plates.md), [face recognition](./faces.md) and [smart search](./smart-search.md),
  each switched on in Settings. See [Modules](./modules.md).
- **Cases** that collect clips about one incident. See [Cases](./cases.md).
- **Users** with levels, permissions and camera scopes, and an audit log. See [Users](./users.md).
- **Health:** every stream is watched, and Bullseye tells you when a camera stops recording what it
  should. See [Health](./health.md).

## What does not work yet

- **Images that use a GPU.** Detection runs on the CPU; images for Intel and NVIDIA GPUs come later.
  See [Hardware](./hardware.md).
- **Analysis and search on a separate machine.** Today a tier is one machine.
- **Measured hardware tiers.** The tiers on [Hardware](./hardware.md) are planned targets, not
  measurements.
- **Testing on ARM hardware.** Each release's ARM image is only checked to start and answer its health check on
  an ARM machine; no end-to-end test runs on ARM, and it has not been tested on ARM servers.

## Licence and source

Bullseye is under the GNU Affero General Public License, version 3 or later. Because you use it over a
network, the licence entitles every user to the source of the exact version running. **Source code**
links to the public repository: on the sign-in page to the repository itself, because the server does
not tell anyone who is not signed in which build it runs; under **System**, once you are signed in, to
the commit the server was built from (the repository's main branch for a development build). A fork that runs a modified server
must point that link at its own source: set `VITE_SOURCE_URL` when building the web app, or
`BULLSEYE_SOURCE_URL` when building the image.

## Where to go next

- To install Bullseye, read [Installation](./installation.md); on Proxmox, [Proxmox](./proxmox.md).
- To see what a camera has to send for Bullseye to take it, read
  [Streams, codecs and audio](./cameras/index.md).
- To see the order of the planned work, read the [Roadmap](./roadmap.md).
