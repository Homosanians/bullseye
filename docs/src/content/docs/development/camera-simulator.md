---
title: Camera simulator
---

CameraSim is a set of simulated cameras for tests. It runs in Docker and serves RTSP streams that behave the same on every machine, so the recorder can be developed and tested without real cameras.

It is a test tool. It is never part of a release, and its login protects nothing.

## What it serves

The simulator is built on MediaMTX with ffmpeg. All streams are 25 fps with a keyframe every second and no B-frames.

| Path | Video | Audio |
| --- | --- | --- |
| `cam1/main` | H.264, 1280x720 | G.711 A-law, 8 kHz |
| `cam1/sub` | H.264, 640x360 | none |
| `cam2/main` | H.265, 1280x720 | AAC, 16 kHz |
| `cam2/sub` | H.265, 640x360 | none |
| `secure/main` | The same video as `cam1/sub` | none |

- `cam1` and `cam2` need no login.
- `secure/main` needs the test login. The file `tools/CameraSim/compose.yaml` names it.
- Port 8554 asks for the login with Digest authentication. Port 8555 serves the same protected stream and asks with Basic authentication.
- The picture is a test pattern with a frame counter. Both streams of `cam1` are cut from one source, so they show the same counter.
- The H.265 streams are short clips that are encoded before the cameras start, and then looped. The clips are kept in a Docker volume, so a start is slower when the volume is new, which it is after `down --volumes`.

## Start and stop

```bash
docker compose -f tools/CameraSim/compose.yaml up --detach --wait
docker compose -f tools/CameraSim/compose.yaml down --volumes
```

`up --wait` returns when every stream answers.

To check the simulator itself, run the smoke script. It starts the simulator, checks the codec and size of every stream and that a wrong password is refused, and stops it again:

```bash
bash tools/CameraSim/smoke.sh
```

With `--keep`, the script leaves the simulator running when every check passed. When a check fails, it stops the simulator all the same.

## Cameras that play your own clips

The test pattern is right for tests and wrong for a picture people look at, such as a screenshot for these pages or a first try of a detector. The clip cameras loop video files from a folder on your machine instead, one camera per file. The files stay in that folder: they are never copied into the repository, so footage whose licence does not allow it is never published with the code.

```bash
CAMERASIM_CLIPS=/path/to/clips docker compose -f tools/CameraSim/compose.yaml -f tools/CameraSim/compose.clips.yaml up --detach --wait clips
CAMERASIM_CLIPS=/path/to/clips docker compose -f tools/CameraSim/compose.yaml -f tools/CameraSim/compose.clips.yaml down --volumes
```

Naming the `clips` service starts the clip cameras alone, without the test cameras. Leave it out to start both.

- Each `.mp4`, `.mov`, `.mkv` or `.webm` file in the folder becomes a camera with two streams, `clips/<name>/main` (H.264, 1280x720) and `clips/<name>/sub` (H.264, 640x360). Both are 25 fps with a keyframe every second and no audio, like the other cameras.
- `<name>` is the file name without its extension, in lower case, with each run of characters that are not a letter or a digit made one `-`. A file called `Front door.mp4` is `clips/front-door/main`.
- The streams are at `rtsp://127.0.0.1:8556/` followed by the path, and need no login. `CAMERASIM_CLIPS_PORT` moves the port.
- A clip is cropped to fill a 16:9 picture, so a portrait or a 4:3 file fills it too.
- Only the first 30 seconds of each file are used, and then looped. `CAMERASIM_CLIP_SECONDS` changes that. A short clip loops sooner, and a loop shows a jump where the clip starts again.
- The clips are encoded once, when the cameras start the first time, and kept in a Docker volume. A start with the same files is quick. After you change a file, stop with `down --volumes`, so it is encoded again.

To add a clip camera to Bullseye, add it by its stream addresses in the add-camera wizard: the main and sub addresses above, with the host that Bullseye reaches the simulator on.

## Addresses

On the machine that runs Docker, the streams are at `rtsp://127.0.0.1:8554/` followed by the path, for example `rtsp://127.0.0.1:8554/cam1/main`.

`tools/CameraSim/recorder.example.json` is a recorder configuration for `cam1` and `cam2`. Its comments show how to add the protected stream with `credentialsEnv`.

## Running a second copy

Three environment variables move the simulator, so that two copies can run side by side:

| Variable | Default | Meaning |
| --- | --- | --- |
| `CAMERASIM_PORT` | 8554 | The host port of the main server |
| `CAMERASIM_BASIC_PORT` | 8555 | The host port of the server that asks with Basic authentication |
| `COMPOSE_PROJECT_NAME` | set by Docker Compose | The name of the Compose project |

The component tests find the simulator through `BULLSEYE_CAMERASIM` (default `rtsp://127.0.0.1:8554`) and `BULLSEYE_CAMERASIM_BASIC` (default `rtsp://127.0.0.1:8555`).

## What it does not simulate yet

The simulator serves RTSP only. It does not answer ONVIF, so discovery and the camera probe cannot be tried against it.
