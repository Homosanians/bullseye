---
slug: /
title: Introduction
---

# Introduction

Bullseye is a self-hosted network video recorder (NVR) for ONVIF and RTSP cameras of any vendor. Its source will be opened under a licence that is not decided yet. The aim is a recorder that runs on a small Intel mini PC with 4 GB of memory, and that adds analysis and search on stronger hardware without becoming a different product.

:::warning Pre-release

Bullseye is pre-release software, not yet relied on to guard anything. There is no release yet; a container image with the recorder, the control plane and the web app is built from every change, and [Installation](./installation.md) says how to run it. Parts of this page describe an earlier state and are rewritten at the end of Phase 1.

:::

## What works today

- **A recorder process.** It reads a JSON configuration file, pulls the main and sub stream of each configured camera over RTSP, and writes H.264 and H.265 video to fragmented MP4 segment files. It reconnects on its own when a camera goes away. See [Configuration](./configuration/index.md) and [Recording and storage](./recording/index.md).
- **The gap checker.** A command-line tool that scans a recordings folder and reports gaps, overlaps, stalls and damaged files. See [Checking recordings](./recording/gapcheck.md).
- **The camera simulator.** Simulated cameras in Docker, with H.264 and H.265 streams and a protected stream, for tests without real hardware. See [Camera simulator](./development/camera-simulator.md).
- **The camera probe.** A command-line tool that finds ONVIF cameras on the local network, logs in, and reports what each stream carries and what its encoder can be set to. See [ONVIF discovery and the probe](./cameras/discovery.md).
- **A web shell.** The app frame, the Devices table and the camera adoption dialog. It runs against an in-memory mock of the API, not against a server. See [Web app](./development/web-app.md).

## What does not work yet

- **The image and the web app are now connected,** which the lines below do not yet say: see [Installation](./installation.md).
- **No live view and no playback.** Recordings are plain MP4 files; you open them with a media player or ffmpeg.
- **No retention.** The recorder never deletes anything. The disk fills up unless you remove old files yourself. The retention rules are designed and listed under [Planned settings](./configuration/planned-settings.md).
- **No audio in recordings.** Audio is received from the camera and then left out: the files hold video only.
- **No camera setup in the product.** Cameras are added by writing their stream addresses into the configuration file. ONVIF discovery exists in the probe tool only.
- **No events, alerts, rules, users, analysis or search.** They are on the [Roadmap](./roadmap.md).

## Where to go next

- To try the recorder against the simulator, start with [Development](./development/index.md).
- To see what a camera has to send for the recorder to take it, read [Streams, codecs and audio](./cameras/index.md).
- To see the order in which the rest is planned, read the [Roadmap](./roadmap.md).
