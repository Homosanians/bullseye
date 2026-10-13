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

The probe finds cameras, logs in to each, watches every stream for a short time and prints what it found as two tables.

### What it needs

- The .NET SDK, to run it from source.
- One ONVIF user name and password. The same login is used for every camera in a run, for ONVIF and for the streams.

The probe needs no other program. It reads the streams with the RTSP driver the recorder uses, and it starts no process.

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
| `--show-hosts` | Print, once at the start, which host each camera index stands for. |
| `--debug-camera CAMERA` | Log everything about one camera at Debug. `CAMERA` is the camera's index in the list the probe prints, or its host. Can be given more than once. |
| `--help` | Print the usage line. |

### How cameras are named

The probe numbers the cameras of a run from 1: in the order you named them, or in the order of their hosts when it found them itself. Every line it prints calls a camera by that index, `camera 3`, and adds the manufacturer and model once the camera has reported them.

An index is a position in one run, not a name that lasts. When a camera joins the network or stops answering discovery, the cameras after it get other indices in the next run.

To see which host an index stands for, add `--show-hosts`. The probe then prints one line per camera before it speaks to any of them:

```text
Hosts, shown because --show-hosts was given; keep these lines to yourself:
  camera 1 = 192.0.2.10
  camera 2 = 192.0.2.11
```

### The login

The probe asks for the user name and the password at the prompt. The password is not shown as you type. An empty user name is taken as `admin`. To run it without a prompt, set the two environment variables `BULLSEYE_CAMERA_USER` and `BULLSEYE_CAMERA_PASSWORD`.

The login stays in the probe's memory. It is not printed, not logged, not written to a file, and not put into an address or a command line, so other users of the computer cannot read it from the process list.

### What it prints

On standard output, two Markdown tables:

1. **What each stream carries:** video codec and profile, resolution, frame rate, keyframe interval, whether there are B-frames, and the audio codec.
2. **What each encoder offers:** codecs, resolutions, frame rates, keyframe interval range, bitrate range, and whether a keyframe arrived when the probe asked for one.

The tables name each camera by the manufacturer and model it reports. They hold no address, user name or password.

On standard error, progress lines and log lines. They name each camera by its index. They hold no host, no address, no user name and no password, and that includes the error messages of cameras and libraries, which often quote the address they failed to reach: every line is checked before it is printed. A camera's host is replaced with the camera's index, any other address with `(address)`, and the login with `***`.

The only lines the probe writes a host into are the ones `--show-hosts` adds. Leave the flag out before you publish the output, and still read it through once: the check has one limit, described under [Things to know](#things-to-know).

A stream address is logged only at Debug, so only with `--debug-camera`. It is logged without its login, with secret parameters masked, and with the camera's index in place of the host.

Each stream takes about 25 seconds, and up to one keyframe interval more. With `--help` the probe prints only its usage line. The exit code is 0 when every camera was read, 1 when something failed or no camera answered, and 2 when the command line cannot be used.

### Where the stream facts come from

The probe opens each stream once with the built-in RTSP driver. It watches for 15 seconds from the first frame, asks the camera for a keyframe, and watches for 7 seconds more.

The request does not go out at the 15-second mark exactly. The probe waits, for less than one keyframe interval, until two fifths of an interval have passed since the last keyframe. A keyframe that then arrives early is clearly an answer to the request; one asked for just before the next keyframe was due could not be told from it.

| Fact | Source |
| --- | --- |
| Video codec | The stream description the camera sends. |
| Profile and resolution | The sequence parameter set of the first keyframe. |
| Frame rate | Counted: the frames received over the time they span. It is the rate the camera sent, not the rate it announces. |
| Keyframe interval | Counted in frames from one keyframe to the next, over the 15 seconds before the keyframe request. |
| B-frames | `yes` when a frame is to be shown before one that arrived ahead of it, which is how B-frames arrive. |
| Audio codec and sample rate | The stream description. |
| Keyframe on request | A keyframe interval that ends after the request and is shorter than four fifths of the usual one. |

Earlier versions of the probe read these facts with `ffprobe`. Two things are lost with it:

- **Audio the driver does not read.** The driver reads G.711 and AAC. A stream with another audio codec shows `none the driver reads`, where `ffprobe` named the codec.
- **Video the driver does not read.** The driver reads H.264 and H.265. Any other video stream shows `could not probe: the built-in driver cannot read this stream`. Bullseye could not record such a stream either.

Three facts are still reported but are worked out differently:

- **Frame rate** is counted from the frames received. `ffprobe` reported the rate the stream announces.
- **B-frames** shows `yes` only when frames did arrive out of display order during the watch. A stream that allows B-frames and sends none shows `none`.
- **Profile** names are the common ones. A rare variant of an H.264 profile is shown under the name of its base profile.

A fact that could not be worked out shows as `not read` or `not measured`.

### Things to know

- **HTTPS certificates are not checked.** Cameras that offer ONVIF over HTTPS use self-signed certificates, and the probe accepts any certificate. Use it only on a network you trust.
- **The probe asks each stream for one keyframe.** That is its only request that is not a read.
- **A JPEG snapshot profile is listed and not opened.** Some cameras list one next to their video profiles.
- **A stream is opened at the camera's own host.** Some cameras put another host into the stream address they report; the probe keeps the path and the port and uses the host it already reached.
- **After one rejected stream login the camera's other streams are not opened.** Cameras lock an account that is tried too often.
- **A host name that stands alone is not recognised.** A camera or a network device may put a host name the probe never used into an error message, outside an address. IP addresses and whole addresses are always removed.
- **What a camera offers is not always what it does.** See [Camera notes](./camera-notes.md).
