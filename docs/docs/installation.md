---
title: Installation
sidebar_position: 1
---

# Installation

:::warning Preview

The image is a preview. It records the cameras listed in a configuration file and has no web
interface yet. This page is rewritten when the image is usable end to end.

:::

Bullseye ships as one container image, `ghcr.io/homosanians/bullseye`, for x86-64 Linux. While
the repository is private the package is private too: sign in to the registry with a token that
may read packages (`docker login ghcr.io`). You need Docker Compose 2.24 or later.

1. Copy `deploy/docker-compose.yml` and `deploy/media.preview.json` from the repository into a
   directory, and rename the second file to `media.json`.
2. Replace the cameras in `media.json` with your own stream addresses. A login never goes in
   that file; see [Camera logins](#camera-logins).
3. Run `docker compose up --detach`.

The container reports unhealthy until `media.json` names real cameras: the file you copied
points at the camera simulator on `127.0.0.1`, which a container on the Compose network cannot
reach, and the container is healthy only while it is writing recordings.

Recordings are standard fragmented MP4 files under the `recordings` volume, one directory per
camera, stream, day and hour.

## Camera logins

A camera that needs a login names a prefix in `media.json` with `credentialsEnv`. The container
reads the login from two environment variables made from that prefix: `<prefix>_USER` and
`<prefix>_PASSWORD`. For example, for a camera at `192.0.2.10`:

```json
{
  "id": "gate",
  "credentialsEnv": "GATE",
  "streams": [{ "role": "main", "address": "rtsp://192.0.2.10:554/stream1" }]
}
```

reads `GATE_USER` and `GATE_PASSWORD`. Copy `deploy/bullseye.env.example` to `bullseye.env`
next to `docker-compose.yml`, give the variables their values, and Compose passes them to the
container. Keep `bullseye.env` out of version control. The address in `media.json` carries no
user name or password; one that does is refused.

## Running from source

The recorder also runs from source. You need the .NET SDK and, for the simulated cameras, Docker.
[Development](./development/index.md) has the steps.
