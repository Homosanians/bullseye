---
title: Hardware
---

# Hardware

:::note Planned targets, not measurements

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

The image holds the recorder, the control plane and the AI host. The recorder copies the cameras' video into files and does not decode it. The AI host decodes the streams it analyses and runs detection on the CPU; no image uses a GPU yet. Memory use has not been published; the recorder writes its own memory use into the log once a minute, so you can watch it on your machine (see [Logging](./troubleshooting/logging.md)).

## Not decided or not tested

- The oldest Intel GPU generation that will be supported.
- AMD integrated GPUs. They are a later target.
- Dedicated GPUs other than NVIDIA.
- Disk sizes. How much disk a camera needs depends on the bitrate of its streams.
