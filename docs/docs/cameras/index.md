---
title: Streams, codecs and audio
---

# Streams, codecs and audio

This page says what the recorder takes from a camera today. It describes the code as it is, not the plan.

## Summary

| | Supported today |
| --- | --- |
| Protocol | RTSP (`rtsp://`), with media over the same TCP connection |
| Video | H.264 and H.265 |
| Audio | G.711 (A-law and µ-law) and AAC; written to the recordings only when `recording.audio` is on, see [Sound](../sound.md) |
| Streams per camera | One or two: main and sub |
| Login | Digest, or Basic when the camera is known to offer nothing else |

Not supported today: RTSP over TLS (`rtsps://`), media over UDP, MJPEG, Opus audio, and every protocol other than RTSP.

## Streams

A camera has one or two streams in the configuration: `main` and `sub`. Each stream is a connection of its own. One stream failing does not touch the other, or any other camera.

Bullseye does not ask a camera to change anything. It records what the camera sends, at whatever resolution, frame rate and keyframe interval the camera is set to.

## Video

The recorder takes the first H.264 or H.265 video track the camera describes. A stream with neither is not recorded.

- Video is never decoded or converted. The camera's encoded video goes into the file as it arrived.
- Recording starts at a keyframe. Frames that arrive before the first keyframe of a connection are dropped, so a stream with a long keyframe interval takes that long to start.
- A camera whose video has parameter sets that change mid-stream is handled: the current file ends and a new one starts with the new parameters.
- H.265 cameras that announce packets out of decoding order are not supported. The recorder logs a warning and takes the packets in the order they arrive, and such video may not play.

## Audio

The recorder sets up the first audio track it can read: G.711 A-law, G.711 µ-law, or AAC. Other audio tracks are skipped.

Audio is recorded only when `recording.audio` is on (it is off by default). See [Sound](../sound.md). If a camera refuses to set up its audio track, the recorder continues with video alone.

## Transport

- The recorder connects over TCP and asks for the media on the same connection (RTSP interleaved). It does not use UDP.
- When the address names no port, 554 is used.
- An `rtsps://` address is not supported yet. See [Recorder configuration](../configuration/index.md#camerasstreams).
- The recorder sends keep-alive requests so the camera does not time the session out.

## Login

The login comes from environment variables, never from the address. See [Credentials](../configuration/index.md#credentials).

- When the camera offers Digest authentication, Digest is used.
- Basic authentication sends the password unprotected, so it is used only when the camera offers nothing but Basic. When the recorder could not read everything the camera offered, it refuses Basic as well, because the part it missed may have been a Digest offer.
- When the camera rejects the login, or asks for one and none is configured, the stream **stops and is not tried again** until the recorder is restarted. Repeating a wrong password locks the account on many cameras. The log says so at error level and names the camera and the stream.

## When a stream goes away

- A stream that delivers no video for `silenceSeconds` (20 by default) is disconnected and connected to again.
- The wait before a new attempt starts at 1 second, doubles after each failed attempt, and is capped at 5 seconds. After a connection that delivered video, it starts over at 1 second.
- The file being written is completed when the connection ends, and a new file starts at the first keyframe of the next connection. The time in between shows as a gap in the [gap checker](../recording/gapcheck.md).
- Time does not go backward across a reconnect: every connection of a stream is placed on the same timeline.

## Timestamps

Each stream's timestamps are mapped from the camera's RTP timestamps to one clock shared by all streams. When a stream's time drifts from that clock or jumps, the recorder logs a warning.

A file never holds a break in time. When the time between two frames steps backward, or jumps forward by much more than the stream's usual frame interval, the current file ends and a new one starts at the next keyframe. [Recording and storage](../recording/index.md#when-a-new-file-starts) lists the cases.
