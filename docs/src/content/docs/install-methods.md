---
title: Install methods
---

Every way of installing Bullseye runs the same container image with the same compose file, so there
is one way to update it whichever way you installed it (see [Updating](./updating.md)). This page
lists the ways that exist, the ways that are planned, and why each one is where it is.

| Method | Status | Why |
| --- | --- | --- |
| **Docker Compose** | Yes, the main way | The compose file is what the project's image tests start, and every other method wraps it. See [Start it](./installation.md#start-it). |
| **Install script** (`install.sh`) | Yes | It checks the server, downloads the compose file and the `.env` template of a release, checks them against the release's checksums and signature, writes them and starts Bullseye. It writes the same files as the compose path, so it adds no second set-up to keep working. It is a file of each release, so it needs no web site of its own. See [Install with the script](./installation.md#install-with-the-script). |
| **Proxmox: Docker in a VM or an LXC container** | Yes, as a docs page | A common home for a recorder. The VM is recommended; the LXC container works with a few settings. See [Proxmox](./proxmox.md). |
| **Proxmox community helper script** | Later | Its scripts live in the community's own repository and are maintained there; new scripts go to its testing repository first. It is submitted there after the first public release. |
| **Unraid Community Applications template** | Later | One template file, once the image is public: host networking for camera discovery, the recordings on a share. |
| **TrueNAS SCALE app, CasaOS app** | Later | Pull requests to their app catalogues, reviewed on their schedule. Both run compose, so they reuse the compose file. |
| **Home Assistant app (add-on)** | Maybe | Decided after the first public release. |
| **Packages for a system without Docker (deb and others)** | Not planned | Bullseye is three processes and a supervisor, with a pinned FFmpeg build, ONNX Runtime and ICU. A package would be a second runtime to support and a second way to update. Reconsidered only if many people ask. |

## What every method shares

- **One image**, `ghcr.io/homosanians/bullseye`, for x86-64 and 64-bit ARM Linux. See
  [Installation](./installation.md).
- **One compose file**, versioned by its compose contract, so a method never needs its own update
  steps. See [The compose contract](./updating.md#the-compose-contract).
- **Detection on the CPU, or on a GPU with a GPU image.** The plain image needs no GPU and passes
  none in. The `-openvino` (Intel) and `-cuda` (NVIDIA) images, x86-64 only, are the same image with
  a GPU runtime added; the compose file holds the device lines for each, commented out, and the
  install script turns them on. A method that wraps the compose file needs no lines of its own.
  See [GPU images](./hardware.md#gpu-images).
