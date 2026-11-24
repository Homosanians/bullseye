---
title: Recorder configuration
---

# Recorder configuration

The recorder is started with one argument: the path of a JSON configuration file.

```bash
dotnet run --project src/Bullseye.Media.Host -- path/to/recorder.json
```

The file names where recordings go, how long a segment is, what is logged, and the cameras. It is read once, at start. To apply a change, stop the recorder and start it again.

This is the configuration of the recorder process as it exists today. The settings planned for the finished product are a different, larger set: see [Planned settings](./planned-settings.md).

## Example

```json
{
  "volumeRoot": "recordings",
  "segmentSeconds": 60,
  "gopCacheBytes": 16777216,
  "logging": {
    "default": "Information",
    "categories": { "Bullseye.Media.Ingest": "Debug" },
    "cameras": { "gate": "Trace" }
  },
  "cameras": [
    {
      "id": "gate",
      "credentialsEnv": "BULLSEYE_GATE",
      "streams": [
        { "role": "main", "address": "rtsp://192.0.2.10:554/stream1" },
        { "role": "sub", "address": "rtsp://192.0.2.10:554/stream2", "silenceSeconds": 40 }
      ]
    }
  ]
}
```

A working file for the simulated cameras is in the repository at `tools/CameraSim/recorder.example.json`.

## Format rules

- Key names are written exactly as shown, in camelCase. They are case-sensitive.
- Comments (`//` and `/* */`) and trailing commas are allowed.
- A key the recorder does not know is an error. So is a value of the wrong type.
- When the file is not valid JSON of the expected shape (a syntax error, an unknown key, a value of the wrong type), the recorder prints that one problem, the first it meets, and exits with code 2.
- When the shape is right and values are wrong (a missing key, a number out of range, a bad address), it prints every such problem it found and exits with code 2.
- The messages never repeat an address, because a wrong address may hold a password.

## Top-level keys

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `volumeRoot` | string | required | The directory the recordings go to. A relative path counts from the working directory. It is created when the first segment is written. |
| `segmentSeconds` | integer, 1 to 3600 | `60` | The length of a segment file. A new file starts at the first keyframe at or after this many seconds, so files are a little longer than the number. |
| `gopCacheBytes` | integer, at least 1 | `16777216` (16 MiB) | The most memory, per stream, for the cache of the most recent video (the last complete group of pictures and the one in progress). The cache is kept for live viewing, which does not exist yet. |
| `logging` | object | see below | What is written to the log. Optional. |
| `cameras` | array | required | The cameras to record. At least one. |

## `logging`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `default` | level name | `Information` | The minimum level for every line that no other rule covers. |
| `categories` | object: prefix to level | none | A minimum level per component. The key is the beginning of a log category, for example `Bullseye.Media.Ingest`. |
| `cameras` | object: camera id to level | none | A minimum level for the lines about one camera. The key must be the `id` of a configured camera. |

The level names are `Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical` and `None`. They are not case-sensitive.

When several rules match a line, the most specific one wins: a camera rule beats a category rule, and a longer category prefix beats a shorter one. [Logging](../troubleshooting/logging.md) explains the rules with examples.

## `cameras[]`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `id` | string | required | The camera's name. It becomes a directory name, so it is limited to lowercase letters, digits, `-` and `_`, must start with a letter or a digit, and is at most 64 characters. Each id is used once. |
| `credentialsEnv` | string | none | The prefix of the two environment variables that hold the camera's login. Letters, digits and `_`, not starting with a digit, at most 64 characters. Leave it out for a camera that asks for no login. See [Credentials](#credentials). |
| `streams` | array | required | One or two streams: a `main`, a `sub`, or both. |

## `cameras[].streams[]`

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `role` | `"main"` or `"sub"` | required | Which stream this is. Each role is used at most once per camera. The role is also the name of the stream's directory. |
| `address` | string | required | The stream's RTSP address, starting with `rtsp://`. It must not hold a user name or a password. |
| `silenceSeconds` | integer, 1 to 3600 | `20` | How long the stream may deliver no video before it is taken for dead and connected to again. |

About `address`:

- The configuration check also lets an `rtsps://` address through, but the recorder cannot connect to one yet: such a stream is not recorded. Use `rtsp://`.
- When the address names no port, 554 is used.

About `silenceSeconds`:

- It must be longer than the stream's keyframe interval, because a new connection delivers nothing until its first keyframe. A shorter value would end every connection before it began.
- Raise it for a stream with a very long group of pictures or a very low frame rate.
- Only video counts. A camera that still answers requests or sends audio, and no video, is treated as dead.

## Credentials

A camera's login is never written in the configuration file. It comes from two environment variables, and the file names only their common prefix.

With `"credentialsEnv": "BULLSEYE_GATE"` the recorder reads:

| Variable | Holds |
| --- | --- |
| `BULLSEYE_GATE_USER` | The user name |
| `BULLSEYE_GATE_PASSWORD` | The password |

```bash
export BULLSEYE_GATE_USER=recorder
export BULLSEYE_GATE_PASSWORD='the camera password'
dotnet run --project src/Bullseye.Media.Host -- recorder.json
```

What happens in each case:

- **No `credentialsEnv`.** The camera is contacted without a login.
- **The user variable is not set or is empty.** An error is logged that names the variable, and the camera's streams are tried without a login.
- **The user variable is set and the password variable is not.** The login uses an empty password.

An address that carries a login is refused when the file is read. This covers a user name or password in front of the host (`rtsp://user:password@host/...`) and a password written as a parameter in the path or the query, as some cameras want it. Remove the login from the address and use `credentialsEnv`.

How the login is sent to the camera, and what happens when the camera rejects it, is described in [Streams, codecs and audio](../cameras/index.md#login).

## Exit codes

| Code | Meaning |
| --- | --- |
| 0 | Stopped in order: every stream ended and every open segment was completed. |
| 1 | Stopped, but a stream or the writing thread did not finish in time. Footage may be missing at the end. |
| 2 | Bad arguments or a configuration that cannot be used. Nothing was recorded. |
| 3 | The segment index (`index.sqlite` under `volumeRoot`) cannot be used: another recorder has it open, it was written by another version, it is another program's database, or it cannot be made. The message says which. Nothing was recorded. |

Stop the recorder with Ctrl+C or SIGTERM. It completes the open segments first, within about 8 seconds in all.

## Analysis replay settings

These are not keys of the recorder's file. An administrator sets them in the web app, under **Settings › Intelligence**, on the **Detection** tab, in the **Analysis replay** card. They apply to all of Bullseye, not per camera, and take effect for the next replay. See [Analysis replay](../troubleshooting/analysis-replay.md).

| Setting | Key | Default | Range | Meaning |
| --- | --- | --- | --- | --- |
| Longest replay | `analysis.replay_max_seconds` | 120 s | 10 to 600 s | The longest span one replay runs. A longer span is refused, and an event longer than this is replayed from its start for this long. |
| Warm-up before the span | `analysis.replay_preroll_seconds` | 5 s | 0 to 30 s | How far before the span the replay starts, so objects already in the picture are followed from the span's first frame. The warm-up is not shown and does not count toward **Longest replay**. |
| Most it may slow live analysis | `analysis.replay_live_impact_percent` | 10 % | 1 to 100 % | How much a replay may slow live analysis, as a share of the detector's time. While live cameras keep the detector busy, a replay gets this share of it so it always moves forward, never ahead of a camera with a track in an alert zone. |
