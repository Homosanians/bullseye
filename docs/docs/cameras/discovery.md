---
title: ONVIF discovery and the probe
---

# ONVIF discovery and the probe

Bullseye has an ONVIF client and a discovery client of its own. Today they are used by one command-line tool, the camera probe. The recorder does not use them yet: it takes stream addresses from its configuration file, and you can use the probe's findings to choose what to put there.

The adoption wizard that will find cameras, log in and read their stream addresses for you is planned. The web app shows its first screens against simulated data only.

## What discovery does

Discovery uses WS-Discovery: one multicast probe on each network interface, then a wait for the cameras' replies.

Multicast does not cross routers. A camera on another subnet is not found, and has to be named by its address.

## What the ONVIF client reads

For one camera, the client:

1. Reads the camera's clock, which needs no login, and remembers how far it is from the computer's clock. Later requests are signed with the camera's time, because a camera rejects a login whose timestamp is too far from its own clock.
2. Logs in and reads the manufacturer and model.
3. Reads the media profiles and the stream address of each profile.
4. Reads what each profile's encoder can be set to: codecs, resolutions, frame rates, keyframe interval range and bitrate range. It asks the newer ONVIF media service first, because only that one reports H.265.
5. Can ask the camera for a keyframe.

The client changes no setting on the camera.

## The camera probe

The probe finds cameras, logs in to each, opens every stream for a short time and prints what it found as two tables.

### What it needs

- The .NET SDK, to run it from source.
- `ffprobe` on the `PATH`. The probe uses ffprobe to open the streams.
- One ONVIF user name and password. The same login is used for every camera in a run.

### Running it

```bash
dotnet run --project tools/CameraProbe
```

Without an address, the probe looks for cameras on the local network for 5 seconds. To skip discovery, name the cameras:

```bash
dotnet run --project tools/CameraProbe -- 192.0.2.10 192.0.2.11
```

| Argument | Meaning |
| --- | --- |
| `address` | A camera's IP address, or the full address of its ONVIF device service. Any number of them. Skips discovery. |
| `--verbose` | Log at Information instead of Warning. |
| `--debug-camera HOST` | Log everything about the camera at that host at Debug. |
| `--help` | Print the usage line. |

### The login

The probe asks for the user name and the password at the prompt. The password is not shown as you type. An empty user name is taken as `admin`. To run it without a prompt, set the two environment variables `BULLSEYE_CAMERA_USER` and `BULLSEYE_CAMERA_PASSWORD`.

### What it prints

On standard output, two Markdown tables:

1. **What each stream carries:** video codec and profile, resolution, frame rate, keyframe interval, whether there are B-frames, and the audio codec.
2. **What each encoder offers:** codecs, resolutions, frame rates, keyframe interval range, bitrate range, and whether a keyframe arrived when the probe asked for one.

The tables name each camera by the manufacturer and model it reports. They hold no address, user name or password.

Progress and log lines go to standard error. Those lines do show each camera's host address, so keep them out of anything you publish. Stream addresses in log lines have their login removed.

Each stream takes about 20 seconds. The exit code is 0 when every camera was read and 1 when something failed or no camera answered.

### Things to know

- **HTTPS certificates are not checked.** Cameras that offer ONVIF over HTTPS use self-signed certificates, and the probe accepts any certificate. Use it only on a network you trust.
- **The probe asks each stream for one keyframe.** That is its only request that is not a read.
- **A JPEG snapshot profile is listed and not opened.** Some cameras list one next to their video profiles.
- **What a camera offers is not always what it does.** See [Camera notes](./camera-notes.md).
