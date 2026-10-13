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
may read packages (`docker login ghcr.io`).

1. Copy `deploy/docker-compose.yml` and `deploy/media.preview.json` from the repository into a
   directory, and rename the second file to `media.json`.
2. Replace the cameras in `media.json` with your own stream addresses. A login never goes in
   that file; see the comment at its top.
3. Run `docker compose up --detach`.

Recordings are standard fragmented MP4 files under the `recordings` volume, one directory per
camera, stream, day and hour.

## Running from source

The recorder also runs from source. You need the .NET SDK and, for the simulated cameras, Docker.
[Development](./development/index.md) has the steps.
