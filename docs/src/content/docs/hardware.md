---
title: Hardware
---

:::note[Planned targets, not measurements]

This page describes what Bullseye is designed to run on. None of it has been benchmarked. Camera counts and frame rates per tier are unknown until they are measured, and no tested-hardware list exists yet.

:::

The plan is one build for every machine. Features switch on according to what the hardware can carry, in three tiers. Each tier adds to the one before it.

| Tier | Hardware | What it is planned to add |
| --- | --- | --- |
| Recorder | An Intel mini PC (NUC class) with 4 GB of memory | Recording, live view, playback, the cameras' own events, alerts, search by filters |
| Analysis | 8 GB of memory or more with an Intel GPU, or a separate machine | Motion and object detection on the server, face recognition, licence plates, [smart search](./smart-search.md) by colour, direction and sentence |
| Search | A dedicated GPU, in the same machine or a separate one | Search across cameras by similarity and by photo |

## Rules the tiers follow

- **Recording never decodes video**, on any tier. The recorder copies the camera's encoded video into files. This is why the Recorder tier can be a small machine.
- **The Recorder tier runs no detection of its own.** It is planned to use the events the cameras themselves send.
- **Smart search runs on the CPU of the analysis worker,** and uses an Intel or NVIDIA GPU when the worker has one. It needs no dedicated GPU.
- **A feature the machine cannot carry stays off**, and the settings are planned to say why.
- **Analysis and Search on a separate machine come later.** Until the multi-machine layout exists, a tier is one machine of the stated size.

## What you can use today

The image holds the recorder, the control plane and the AI host. The recorder copies the cameras' video into files and does not decode it. The AI host decodes the streams it analyses and runs detection on the CPU, or on a GPU with one of the GPU images below. Memory use has not been published; the recorder writes its own memory use into the log once a minute, so you can watch it on your machine (see [Logging](./troubleshooting/logging.md)).

## GPU images

Detection, faces, plates and smart search run on the CPU in the plain image. Two more images run them on a GPU. Each is the plain image with one GPU runtime added, under the same name with a suffix on the tag:

| Image | Tag | Runs detection on | Size | Architecture |
| --- | --- | --- | --- | --- |
| Plain | `X.Y.Z` | The CPU | The base | x86-64 and 64-bit ARM |
| Intel | `X.Y.Z-openvino` | An Intel integrated or Arc GPU, through OpenVINO; then OpenVINO on the CPU | About 0.4 GB more (estimated) | x86-64 |
| NVIDIA | `X.Y.Z-cuda` | An NVIDIA GPU, through CUDA 12 | About 3.3 GB more (estimated): the CUDA and cuDNN libraries | x86-64 |

The moving tags have the same suffix: `latest-openvino`, `X.Y-cuda`, and `edge-cuda` for development builds of `main` when they are made. [Staging builds](./updating.md#channels-and-tags) have no GPU images. Set `BULLSEYE_VARIANT=openvino` or `cuda` in `.env` to run one; the compose file adds the suffix to `BULLSEYE_VERSION`. The [install script](./installation.md#install-with-the-script) does this for you.

### What the GPU image needs

- **Intel:** the container sees the GPU through `/dev/dri`, and its user must be in the group that owns the render node (`renderD128`). The compose file has the block for it, commented out between `# >>> Intel GPU` and `# <<< Intel GPU`: uncomment it and put the node's group number in place of `RENDER_GID` (`stat -c %g /dev/dri/renderD128`). The image carries Intel's GPU compute runtime in two builds: the current one for recent graphics, and its legacy build for older generations (from about the 6th-generation Core processors). Which generations work has not been tested on real hardware yet.
- **NVIDIA:** the NVIDIA driver on the server, version 525 or later, and the [NVIDIA Container Toolkit](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html), which passes the GPU into the container. Uncomment the block between `# >>> NVIDIA GPU` and `# <<< NVIDIA GPU` in the compose file. The image carries CUDA 12.8 and cuDNN 9. Which GPU generations it runs on has not been measured yet.
  - The toolkit must also be configured for Docker: `sudo nvidia-ctk runtime configure --runtime=docker`, then restart Docker. The install script checks this and prints the command when the toolkit is installed but not configured.
  - On Windows with Docker Desktop (WSL 2 backend), install the NVIDIA driver on Windows; Docker Desktop passes the GPU in through WSL with the same compose block, and the install script, run in the WSL distribution, finds it (`/dev/dxg` with the driver's `libcuda` in `/usr/lib/wsl/lib`). This path is tested with stubs only, not yet on a real GPU. Bullseye lists that GPU as "NVIDIA GPU (through WSL 2)", as the driver does not name the model there.

The updater changes only `.env`, so the uncommented block stays through updates. A release published without one of the GPU images is refused by the updater on a server that runs that image, rather than moved to the CPU image.

### When the GPU is not used

The AI host tries the devices in order, and a device it cannot use is passed over with the reason in its log:

```
The model yolo26n cannot run on cuda, so the next device is tried: No NVIDIA driver reached this container: pass the GPU in through the NVIDIA Container Toolkit. ...
The model yolo26n runs on cpu, not on the first device of the order, cuda
```

Detection carries on on the CPU, so a missing driver or device never stops it. **Settings, Intelligence** says what detection runs on ("Detection runs on"), so a GPU image running on the CPU is easy to spot; the reason is in the log (see [Logging](./troubleshooting/logging.md)). The order is `openvino-gpu`, `openvino-cpu`, `cpu` in the Intel image and `cuda`, `cpu` in the NVIDIA image. The image's `BULLSEYE_AI_DEVICES` sets it; to change it, add that variable to the `bullseye` service's `environment:` in the compose file, for example `BULLSEYE_AI_DEVICES: cpu` to keep a GPU image on the CPU.

## Not decided or not tested

- The GPU images on real hardware: they are built and their fallback tested, but not yet measured on a GPU.
- AMD integrated GPUs. They are a later target.
- Dedicated GPUs other than NVIDIA.
- Disk sizes. How much disk a camera needs depends on the bitrate of its streams.
